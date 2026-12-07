// Where KUDUTREE starts: the command line (a folder or drive to scan, a saved scan to open, the cleaning page, the
// self-test) and the main window.
using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Kudutree.Core;
using Kudutree.Views;

namespace Kudutree
{
    public static class Program
    {
        /// <summary>
        /// KUDUTREE.exe                     open
        /// KUDUTREE.exe --scan "D:\x"       open and scan a folder or drive (the right-click menu)
        /// KUDUTREE.exe --scan C:\ --fast   the fast scan (used after restarting as administrator)
        /// KUDUTREE.exe --open scan.kudutree   open a saved scan (also when a .kudutree file is opened)
        /// KUDUTREE.exe --register-shell | --unregister   used by the installer
        /// KUDUTREE.exe --self-test         automated checks for the build
        /// KUDUTREE.exe --size | --duplicates ...   for scripts, no window (Core/Commands.cs; --help lists them)
        /// </summary>
        [STAThread]
        public static int Main(string[] args)
        {
            Portable.Start(); // a portable copy keeps everything next to itself
            if (Commands.IsScript(args)) return Commands.Run(args);

            bool Has(string name) => args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            string Value(string name)
            {
                for (var i = 0; i < args.Length - 1; i++)
                    if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
                return null;
            }

            var app = new App();
            if (Has("--self-test")) return app.RunSelfTest();
            if (Has("--register-shell"))
            {
                Settings.ShellMenu = true;
                ShellIntegration.Register();
                return 0;
            }
            if (Has("--unregister"))
            {
                ShellIntegration.Remove();
                return 0;
            }
            var open = Value("--open") ?? args.FirstOrDefault(a => a.EndsWith(SavedScan.Extension, StringComparison.OrdinalIgnoreCase));
            return app.Run(Value("--scan"), Has("--fast"), open, Has("--clean"));
        }
    }

    public sealed class App : Application
    {
        /// <summary>Starts the app, scanning or opening what was given.</summary>
        public int Run(string scan, bool fast, string open, bool clean = false)
        {
            Startup += (s, e) =>
            {
                Init();
                var main = new MainWindow();
                MainWindow = main;
                main.Show();
                ShellIntegration.Refresh();
                if (clean) main.ShowClean();
                else if (!string.IsNullOrEmpty(open)) main.OpenSavedScan(open);
                else if (!string.IsNullOrEmpty(scan)) main.StartScan(scan, fast ? true : (bool?)null);
            };
            return Run();
        }

        /// <summary>Runs the self-test instead of the app, and returns its result as the exit code.</summary>
        public int RunSelfTest()
        {
            var code = 1;
            Startup += (s, e) =>
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                DispatcherUnhandledException += OnUnhandledException;
                code = SelfTest.Run();
                Shutdown(code);
            };
            Run();
            return code;
        }

        /// <summary>
        /// What both ways of starting need: closing with the last window, the theme, the language and the error
        /// handler.
        /// </summary>
        internal void Init()
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            DispatcherUnhandledException += OnUnhandledException;
            SafetyNet.Install(); // says so if an error behind the window closes the app
            LangUi.Start(); // the app in the chosen language
            ThemeManager.Init(Settings.Theme);
            ThemeManager.WatchSystem();
        }

        /// <summary>
        /// Shows an error that wasn't expected instead of closing the app (the self-test keeps it as a failure).
        /// </summary>
        private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (SelfTest.Running)
            {
                SelfTest.Errors.Add(e.Exception.ToString());
                e.Handled = true;
                return;
            }
            Dialogs.Error(MainWindow?.IsVisible == true ? MainWindow : null, "Something went wrong:\n\n" + e.Exception.Message);
            e.Handled = true;
        }
    }
}
