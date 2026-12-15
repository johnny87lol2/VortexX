using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VortexX.Services;

namespace VortexX.Views
{
    public partial class LoadingWindow : Window
    {
        public bool IsClosed;

        public LoadingWindow()
        {
            InitializeComponent();
            ThemeColors c = Theme.Current;
            Root.Background = Br(c.Bg1);
            Root.BorderBrush = Br(c.Border);
            LogoText.Foreground = Br(c.Accent);
            StatusText.Foreground = Br(c.Gray);
            Track.Background = Br(c.Border);
            Bar.Background = Br(c.Accent);
            BtnClose.Background = Br(c.Card);
            BtnClose.Foreground = Br(c.Gray);
            BtnClose.BorderBrush = Br(c.Border);
            BtnClose.Content = Lang.T("load.close");
            Loaded += OnLoaded;
            base.Closed += (a, b) => { IsClosed = true; };
        }

        static SolidColorBrush Br(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            StartIndeterminate();
        }

        public void StartIndeterminate()
        {
            double w = Track.ActualWidth;
            Bar.Width = 120;
            if (!Motion.Enabled)
            {
                Bar.Width = w * 0.4;
                return;
            }
            var anim = new DoubleAnimation(-Bar.Width, w, TimeSpan.FromMilliseconds(1300));
            anim.RepeatBehavior = RepeatBehavior.Forever;
            anim.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
            BarMove.BeginAnimation(TranslateTransform.XProperty, anim);
        }

        public void SetProgress(int pct)
        {
            BarMove.BeginAnimation(TranslateTransform.XProperty, null);
            BarMove.X = 0;
            Bar.Width = Math.Max(0, Track.ActualWidth * pct / 100.0);
        }

        static async Task<bool> UpdateRobloxCore(LoadingWindow w, string dir, Action<string> log, bool fresh = false)
        {
            w.SetStatus(Lang.T(fresh ? "load.installing" : "load.updating"));
            try
            {
                await RobloxService.InstallAsync(dir,
                    (p, m) => w.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        w.SetProgress(p);
                        w.SetStatus(string.Format(Lang.T(fresh ? "load.installingpct" : "load.updatingpct"), p));
                    })),
                    m => { if (log != null) log(m); });
                return true;
            }
            catch (Exception ex)
            {
                if (log != null) log(string.Format(Lang.T("load.updatefail"), ex.Message));
                if (fresh) throw;
                return false;
            }
            finally
            {
                w.StartIndeterminate();
            }
        }

        public static async Task UpdateRobloxStandalone(string dir, Action<string> log)
        {
            var w = new LoadingWindow();
            w.SetStatus(Lang.T("load.updating"));
            w.Show();
            try { await UpdateRobloxCore(w, dir, log); }
            finally { if (!w.IsClosed) w.Close(); }
        }

        public void SetStatus(string text)
        {
            StatusText.Text = text;
        }

        void Window_Down(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        public static async Task<bool> LaunchWithProgress(string dir, bool flush, bool power, Action<string> log, string uri)
        {
            var w = new LoadingWindow();
            w.SetStatus(Lang.T("load.preparing"));
            w.Show();
            try
            {
                if (!RobloxService.IsInstalled(dir))
                {
                    App.Logger.WriteLine("AutoInstall", "Roblox not installed, installing to " + dir);
                    await UpdateRobloxCore(w, dir, log, true);
                    w.SetStatus(Lang.T("load.preparing"));
                }
                bool auto = App.Settings.Prop.AutoUpdateRoblox;
                bool running = RobloxService.IsRunning();
                App.Logger.WriteLine("AutoUpdate", "enabled=" + auto + " running=" + running + " installed=" + RobloxService.GetInstalledVersion(dir));
                if (auto && !running)
                {
                    string newVer = null;
                    try { newVer = await RobloxService.GetUpdateVersionAsync(dir); }
                    catch (Exception ex) { App.Logger.WriteLine("AutoUpdate", "check failed: " + ex.Message); }
                    App.Logger.WriteLine("AutoUpdate", "update version=" + (newVer ?? "none"));
                    if (newVer != null) await UpdateRobloxCore(w, dir, log);
                    w.SetStatus(Lang.T("load.preparing"));
                }
                Action<string> both = m =>
                {
                    if (log != null) log(m);
                    w.Dispatcher.BeginInvoke(new Action(() => w.SetStatus(m)));
                };
                bool ok = await Task.Run(() => RobloxService.Launch(dir, flush, power, both, uri));
                if (ok)
                {
                    w.SetStatus(Lang.T("load.waiting"));
                    for (int i = 0; i < 40 && !w.IsClosed && !RobloxService.IsRunning(); i++)
                        await Task.Delay(500);
                    w.SetStatus(Lang.T("load.done"));
                    await Task.Delay(700);
                    RobloxService.EnsureProtocols(dir);
                    var fix = Task.Run(async () =>
                    {
                        foreach (int ms in new int[] { 3000, 7000, 15000 })
                        {
                            await Task.Delay(ms);
                            if (App.Settings.Prop.WebJoin) RobloxService.EnsureProtocols(dir);
                        }
                    });
                }
                return ok;
            }
            finally
            {
                if (!w.IsClosed) w.Close();
            }
        }
    }
}
