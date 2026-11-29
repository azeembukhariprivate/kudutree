// Reading photos with Windows' own picture readers, for "Photos that look alike": each photo opened small (which is
// quick) and turned upright, for its fingerprint, size as shown and when it was taken; and the small pictures in the
// list, made in the background as rows come into view. Photos are only ever read, never changed.
// lang.py: only Lang.T texts
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kudutree.Core;

namespace Kudutree.Views
{
    public static class PhotoReader
    {
        /// <summary>How big a photo is opened for its fingerprint (the longer side, in pixels).</summary>
        private const int LookSide = 96;
        /// <summary>How big the small pictures in the list are.</summary>
        private const int SmallSide = 72;

        /// <summary>
        /// Reads the photos' fingerprints on a few background threads (fingerprints from <paramref name="store"/> when the
        /// file hasn't changed). Photos Windows can't open are counted in <see cref="LookAlikeProgress.Unreadable"/>.
        /// </summary>
        public static List<Photo> ReadAll(IList<Node> files, LookStore store, LookAlikeProgress progress, CancellationToken token)
        {
            progress.Total = files.Count;
            progress.Done = 0;
            var found = new ConcurrentBag<Photo>();
            var queue = new ConcurrentQueue<Node>();
            foreach (var f in files)
            {
                if (store != null && store.TryGet(f, out var known))
                {
                    found.Add(known);
                    progress.Done++;
                }
                else queue.Enqueue(f);
            }
            var threads = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
            var workers = new List<Thread>();
            for (var i = 0; i < threads; i++)
            {
                var t = new Thread(() =>
                {
                    try
                    {
                        while (!token.IsCancellationRequested && queue.TryDequeue(out var node))
                        {
                            var photo = Read(node);
                            if (photo == null) Interlocked.Increment(ref progress.Unreadable);
                            else
                            {
                                found.Add(photo);
                                store?.Put(photo);
                            }
                            Interlocked.Increment(ref progress.Done);
                        }
                    }
                    finally
                    {
                        Dispatcher.CurrentDispatcher.InvokeShutdown(); // the pictures made a dispatcher for this thread
                    }
                }) { IsBackground = true, Name = "KUDUTREE photos", Priority = ThreadPriority.BelowNormal };
                t.SetApartmentState(ApartmentState.STA); // some of Windows' picture readers need it
                workers.Add(t);
                t.Start();
            }
            foreach (var t in workers) t.Join();
            token.ThrowIfCancellationRequested();
            return found.ToList();
        }

        /// <summary>A photo's fingerprint, size as shown and when it was taken; null when Windows can't open it.</summary>
        public static Photo Read(Node node)
        {
            var small = Load(node.Path, LookSide, LookAlike.MinSide, out var width, out var height, out var taken);
            if (small == null) return null;
            try
            {
                var pixels = Pixels(small, out var w, out var h);
                return new Photo { Node = node, Look = LookAlike.Fingerprint(pixels, w, h), Width = width, Height = height, Taken = taken };
            }
            catch (Exception ex) when (IsReadProblem(ex))
            {
                LastProblem = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }

        /// <summary>A small picture of a photo for the list (frozen, so any thread can show it); null when it can't be opened.</summary>
        public static BitmapSource Small(string path) => Load(path, SmallSide, 0, out _, out _, out _);

        /// <summary>The last reason a photo couldn't be opened (for the self-test's log).</summary>
        public static string LastProblem;

        /// <summary>
        /// Opens a photo at most maxSide pixels on its longer side, turned upright, frozen; with its size as shown and when
        /// it was taken. Null when Windows can't open it, or it's smaller than minSide on its longer side.
        /// </summary>
        private static BitmapSource Load(string path, int maxSide, int minSide, out int width, out int height, out DateTime? taken)
        {
            width = height = 0;
            taken = null;
            try
            {
                using (var fs = new FileStream(Paths.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                {
                    var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if (decoder.Frames.Count == 0) return null;
                    var frame = decoder.Frames[0];
                    int w = frame.PixelWidth, h = frame.PixelHeight;
                    if (w <= 0 || h <= 0 || Math.Max(w, h) < minSide) return null;
                    var meta = SafeMetadata(frame);
                    var orientation = Orientation(meta);
                    taken = Taken(meta);
                    fs.Position = 0;
                    var bitmap = Open(fs, w, h, maxSide, orientation);
                    var turned = orientation >= 5 && orientation <= 8;
                    width = turned ? h : w;
                    height = turned ? w : h;
                    return bitmap;
                }
            }
            catch (Exception ex) when (IsReadProblem(ex))
            {
                LastProblem = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }

        /// <summary>Opens a picture at most maxSide pixels on its longer side, turned upright, frozen.</summary>
        private static BitmapSource Open(Stream stream, int width, int height, int maxSide, int orientation)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = stream;
            if (Math.Max(width, height) > maxSide)
            {
                if (width >= height) image.DecodePixelWidth = maxSide;
                else image.DecodePixelHeight = maxSide;
            }
            image.EndInit();
            BitmapSource bitmap = image;
            if (Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) > maxSide * 1.05)
            {
                var scale = (double)maxSide / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
                bitmap = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
            }
            bitmap = Orient(bitmap, orientation);
            if (bitmap.CanFreeze) bitmap.Freeze();
            return bitmap;
        }

        /// <summary>Turns (and mirrors) a picture the way the photo's orientation 1-8 says.</summary>
        private static BitmapSource Orient(BitmapSource b, int orientation)
        {
            Transform t;
            switch (orientation)
            {
                case 2: t = new ScaleTransform(-1, 1); break;
                case 3: t = new RotateTransform(180); break;
                case 4: t = new ScaleTransform(1, -1); break;
                case 5: t = new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(270) } }; break;
                case 6: t = new RotateTransform(90); break;
                case 7: t = new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(90) } }; break;
                case 8: t = new RotateTransform(270); break;
                default: return b;
            }
            return new TransformedBitmap(b, t);
        }

        /// <summary>A picture's pixels (blue, green, red, alpha).</summary>
        private static byte[] Pixels(BitmapSource b, out int width, out int height)
        {
            var converted = b.Format == PixelFormats.Bgra32 ? b : new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            width = converted.PixelWidth;
            height = converted.PixelHeight;
            var pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }

        /// <summary>The details inside a photo, or null.</summary>
        private static BitmapMetadata SafeMetadata(BitmapFrame frame)
        {
            try { return frame.Metadata as BitmapMetadata; }
            catch (Exception ex) when (IsReadProblem(ex)) { return null; }
        }

        /// <summary>Reads a detail from a photo, or null.</summary>
        private static object Query(BitmapMetadata meta, string query)
        {
            if (meta == null) return null;
            try { return meta.ContainsQuery(query) ? meta.GetQuery(query) : null; }
            catch (Exception ex) when (IsReadProblem(ex)) { return null; }
        }

        /// <summary>Which way up the photo was taken (1 = as stored).</summary>
        private static int Orientation(BitmapMetadata meta)
        {
            foreach (var q in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}", "System.Photo.Orientation" })
            {
                var v = Query(meta, q);
                if (v is ushort u && u >= 1 && u <= 8) return u;
            }
            return 1;
        }

        /// <summary>When the photo was taken, if it says.</summary>
        private static DateTime? Taken(BitmapMetadata meta)
        {
            foreach (var q in new[] { "/app1/ifd/exif/{ushort=36867}", "/ifd/exif/{ushort=36867}" })
                if (Query(meta, q) is string s && DateTime.TryParseExact(s.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                    return when;
            try
            {
                if (meta?.DateTaken is string text && DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var when)) return when;
            }
            catch (Exception ex) when (IsReadProblem(ex)) { }
            return null;
        }

        /// <summary>The problems a photo that can't be opened gives.</summary>
        private static bool IsReadProblem(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException ||
            ex is InvalidOperationException || ex is FileFormatException || ex is System.Runtime.InteropServices.COMException ||
            ex is OverflowException || ex is OutOfMemoryException;

        // ------------------------------------------------------------------ the small pictures in the list

        /// <summary>Rows waiting for their picture (the newest asked for first: those are the ones in view).</summary>
        private static readonly ConcurrentStack<ItemRow> Waiting = new ConcurrentStack<ItemRow>();
        /// <summary>Wakes the picture thread.</summary>
        private static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        /// <summary>The thread making pictures, once started.</summary>
        private static Thread _worker;
        /// <summary>The window's dispatcher, to hand pictures back.</summary>
        private static Dispatcher _ui;

        /// <summary>Asks for a row's small picture; the row is told when it's ready.</summary>
        public static void Request(ItemRow row)
        {
            if (row?.PhotoPath == null) return;
            _ui = _ui ?? Dispatcher.CurrentDispatcher;
            Waiting.Push(row);
            if (_worker == null)
            {
                _worker = new Thread(() =>
                {
                    while (true)
                    {
                        Wake.WaitOne();
                        while (Waiting.TryPop(out var r))
                        {
                            BitmapSource picture;
                            try { picture = Small(r.PhotoPath); }
                            catch (Exception ex)
                            {
                                // Whatever goes wrong with one picture, the others still come.
                                LastProblem = ex.GetType().Name + ": " + ex.Message;
                                picture = null;
                            }
                            if (picture != null) _ui.BeginInvoke(new Action(() => r.SetPicture(picture)));
                        }
                    }
                }) { IsBackground = true, Name = "KUDUTREE small pictures", Priority = ThreadPriority.BelowNormal };
                _worker.SetApartmentState(ApartmentState.STA);
                _worker.Start();
            }
            Wake.Set();
        }

        /// <summary>Forgets the rows still waiting (the list was filled again).</summary>
        public static void Forget() => Waiting.Clear();
    }
}
