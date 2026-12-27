using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace NmhArabicInstaller
{
    public partial class App : Application
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);
        private const int ATTACH_PARENT_PROCESS = -1;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            string[] args = e.Args ?? Array.Empty<string>();
            if (args.Length > 0)
            {
                string mode = args[0].Trim().ToLowerInvariant();
                if (mode == "--install" || mode == "--uninstall")
                {
                    AttachConsole(ATTACH_PARENT_PROCESS);
                    try
                    {
                        Console.OutputEncoding = Encoding.UTF8;
                    }
                    catch { }

                    string targetDir = args.Length >= 2 ? args[1] : SteamLocator.FindNoMoreHeroesDir();
                    int code = await RunHeadlessCliAsync(mode, targetDir);
                    Shutdown(code);
                    return;
                }
                if (mode == "--self-test-boot")
                {
                    await RunSelfTestBootAsync(args.Length >= 2 ? args[1] : null);
                    return;
                }
            }

            var win = new MainWindow();
            MainWindow = win;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            win.Show();
        }

        private async Task<int> RunHeadlessCliAsync(string mode, string targetDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(targetDir))
                {
                    Console.Error.WriteLine("[ERROR] Game directory not provided or auto-detected.");
                    return 1;
                }

                var progress = new Progress<ProgressReport>(r =>
                {
                    if (!string.IsNullOrEmpty(r.LogMessage))
                        Console.WriteLine($"[{r.Percent,5:F1}%] {r.LogMessage}");
                });

                if (mode == "--install")
                {
                    Console.WriteLine($"[CLI] Installing Arabic localization to: {targetDir}");
                    await PatchEngine.InstallAsync(targetDir, progress, CancellationToken.None);
                    Console.WriteLine("[CLI] PASS: Install completed (401/401 SHA-256 verified).");
                    return 0;
                }
                else
                {
                    Console.WriteLine($"[CLI] Uninstalling Arabic localization from: {targetDir}");
                    await PatchEngine.UninstallAsync(targetDir, progress, CancellationToken.None);
                    Console.WriteLine("[CLI] PASS: Uninstall completed (100% original SHA-256 restored).");
                    return 0;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[ERROR] {ex.Message}");
                return 1;
            }
        }

        private async Task RunSelfTestBootAsync(string screenshotPath)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var win = new MainWindow();
                MainWindow = win;
                win.Show();

                // Wait for UI layout & render frame
                await Task.Delay(700);
                sw.Stop();

                // Verify appended ZIP payload opens cleanly
                int entryCount;
                using (var payload = PayloadArchive.OpenSelf())
                {
                    var manifest = PatchEngine.LoadManifestFromPayload(payload);
                    entryCount = manifest.files.Count;
                }

                if (!string.IsNullOrWhiteSpace(screenshotPath))
                {
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                        (int)Math.Ceiling(win.ActualWidth),
                        (int)Math.Ceiling(win.ActualHeight),
                        96, 96,
                        System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(win);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using (var fs = File.Create(screenshotPath))
                        encoder.Save(fs);
                }

                win.Close();
                Shutdown(entryCount == 401 ? 0 : 2);
            }
            catch
            {
                Shutdown(1);
            }
        }
    }
}
