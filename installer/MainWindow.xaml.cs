using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NmhArabicInstaller
{
    public partial class MainWindow : Window
    {
        private ReleaseManifest _manifest;
        private bool _isBusy;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += MainWindow_Loaded;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            AppendLog("مرحباً بك في المثبّت الذكي لتعريب No More Heroes (الإصدار 1.0).");

            try
            {
                using (var payload = PayloadArchive.OpenSelf())
                {
                    _manifest = PatchEngine.LoadManifestFromPayload(payload);
                    double mb = payload.PayloadLength / (1024.0 * 1024.0);
                    string mbStr = mb.ToString("F1", CultureInfo.InvariantCulture);
                    TxtPayloadInfo.Text = $"الحزمة المدمجة: {_manifest.file_count} ملفاً ({mbStr} MB)";
                    AppendLog($"تم التحقق من حزمة البيانات الملحقة بنجاح ({_manifest.file_count} ملفاً، {mbStr} MB).");
                }
            }
            catch (Exception ex)
            {
                TxtPayloadInfo.Text = "خطأ في الحزمة المدمجة!";
                TxtPayloadInfo.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x52, 0x52));
                AppendLog($"[خطأ] تعذّرت قراءة حزمة البيانات الملحقة: {ex.Message}");
            }

            RunAutoDetect();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                MessageBox.Show("الرجاء الانتظار حتى تكتمل العملية الحالية لحماية ملفات اللعبة.", "العملية قيد التنفيذ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Close();
        }

        private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void TabInstallBtn_Click(object sender, RoutedEventArgs e)
        {
            InstallView.Visibility = Visibility.Visible;
            InfoView.Visibility = Visibility.Collapsed;
            TabInstallBtn.BorderBrush = (Brush)FindResource("CrimsonBrush");
            TabInstallBtn.Foreground = Brushes.White;
            TabInfoBtn.BorderBrush = Brushes.Transparent;
            TabInfoBtn.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x94, 0xAB));
        }

        private void TabInfoBtn_Click(object sender, RoutedEventArgs e)
        {
            InstallView.Visibility = Visibility.Collapsed;
            InfoView.Visibility = Visibility.Visible;
            TabInfoBtn.BorderBrush = (Brush)FindResource("CyanBrush");
            TabInfoBtn.Foreground = Brushes.White;
            TabInstallBtn.BorderBrush = Brushes.Transparent;
            TabInstallBtn.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x94, 0xAB));
        }

        private void BtnAutoDetect_Click(object sender, RoutedEventArgs e) => RunAutoDetect();

        private void RunAutoDetect()
        {
            string found = SteamLocator.FindNoMoreHeroesDir();
            if (!string.IsNullOrEmpty(found))
            {
                TxtGameDir.Text = found;
                AppendLog($"تم اكتشاف مجلد اللعبة تلقائياً: {found}");
            }
            else
            {
                AppendLog("لم يُعثر على مجلد اللعبة تلقائياً — يمكنك اختياره عبر زر (استعراض...).");
                RefreshFolderStatus();
            }
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "اختر المجلد الرئيسي للعبة No More Heroes (الذي يحتوي على nmh.exe)";
                dlg.ShowNewFolderButton = false;
                if (Directory.Exists(TxtGameDir.Text))
                    dlg.SelectedPath = TxtGameDir.Text;

                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    TxtGameDir.Text = dlg.SelectedPath;
                }
            }
        }

        private void TxtGameDir_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            RefreshFolderStatus();
        }

        private void RefreshFolderStatus()
        {
            if (_isBusy) return;
            var st = PatchEngine.InspectGameFolder(TxtGameDir.Text, _manifest);
            TxtFolderStatus.Text = st.SummaryAr;

            if (!st.HasNmhExe || st.IsRunning || !st.IsSupportedExe)
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x52, 0x52));
                BtnInstall.IsEnabled = false;
                BtnInstall.Content = "تثبيت التعريب العربي الآن (401 ملفاً)";
                BtnUninstall.IsEnabled = st.HasBackup && st.HasNmhExe && !st.IsRunning;
            }
            else if (st.IsAlreadyPatched)
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF));
                BtnInstall.IsEnabled = _manifest != null;
                BtnInstall.Content = "إعادة تثبيت / إصلاح التعريب (401 ملفاً)";
                BtnUninstall.IsEnabled = st.HasBackup;
            }
            else
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x00, 0xE6, 0x76));
                BtnInstall.IsEnabled = _manifest != null;
                BtnInstall.Content = "تثبيت التعريب العربي الآن (401 ملفاً)";
                BtnUninstall.IsEnabled = st.HasBackup;
            }
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            TxtGameDir.IsEnabled = !busy;
            BtnBrowse.IsEnabled = !busy;
            BtnAutoDetect.IsEnabled = !busy;
            BtnInstall.IsEnabled = !busy;
            BtnUninstall.IsEnabled = !busy;
            if (!busy) RefreshFolderStatus();
        }

        private void AppendLog(string line)
        {
            string ts = DateTime.Now.ToString("HH:mm:ss");
            TxtLog.AppendText($"[{ts}] {line}{Environment.NewLine}");
            TxtLog.ScrollToEnd();
        }

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            string gameDir = TxtGameDir.Text.Trim();
            if (!SteamLocator.IsValidGameDir(gameDir))
            {
                MessageBox.Show("لم يتم العثور على ملف nmh.exe في المجلد المختار.", "مسار غير صالح", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            SetBusy(true);
            MainProgress.Value = 0;
            TxtPercent.Text = "0%";

            var progress = new Progress<ProgressReport>(r =>
            {
                MainProgress.Value = Math.Max(0, Math.Min(100, r.Percent));
                TxtPercent.Text = $"{(int)Math.Round(MainProgress.Value)}%";
                if (!string.IsNullOrEmpty(r.Phase)) TxtPhase.Text = r.Phase;
                if (!string.IsNullOrEmpty(r.Detail)) TxtDetail.Text = r.Detail;
                if (!string.IsNullOrEmpty(r.LogMessage)) AppendLog(r.LogMessage);
            });

            try
            {
                await PatchEngine.InstallAsync(gameDir, progress, CancellationToken.None);
                MessageBox.Show(
                    "تم تثبيت تعريب No More Heroes بنجاح تام والتحقق من SHA-256 لـ 401/401 ملفاً!\n\nشغّل اللعبة عبر Steam وتأكد من اختيار اللغة الإنجليزية (English).",
                    "اكتمل التثبيت بنجاح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppendLog($"[خطأ] {ex.Message}");
                TxtPhase.Text = "فشل التثبيت";
                MessageBox.Show(ex.Message, "تعذّر إكمال التثبيت", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void BtnUninstall_Click(object sender, RoutedEventArgs e)
        {
            string gameDir = TxtGameDir.Text.Trim();
            var confirm = MessageBox.Show(
                "هل تريد إزالة التعريب واستعادة جميع ملفات No More Heroes الأصلية 100% من _ArabicPatchBackup؟\n(لن يتم المساس بملفات التخزين .sav أبداً.)",
                "تأكيد إزالة التعريب",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy(true);
            MainProgress.Value = 0;
            TxtPercent.Text = "0%";

            var progress = new Progress<ProgressReport>(r =>
            {
                MainProgress.Value = Math.Max(0, Math.Min(100, r.Percent));
                TxtPercent.Text = $"{(int)Math.Round(MainProgress.Value)}%";
                if (!string.IsNullOrEmpty(r.Phase)) TxtPhase.Text = r.Phase;
                if (!string.IsNullOrEmpty(r.Detail)) TxtDetail.Text = r.Detail;
                if (!string.IsNullOrEmpty(r.LogMessage)) AppendLog(r.LogMessage);
            });

            try
            {
                await PatchEngine.UninstallAsync(gameDir, progress, CancellationToken.None);
                MessageBox.Show(
                    "تمت إزالة التعريب بنجاح واستعادة لعبة No More Heroes أصلية 100% (مع التحقق من SHA-256) وبقاء ملفات التخزين (.sav) سليمة تماماً.",
                    "اكتملت الإزالة بنجاح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppendLog($"[خطأ] {ex.Message}");
                TxtPhase.Text = "فشلت الإزالة";
                MessageBox.Show(ex.Message, "تعذّرت إزالة التعريب", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }
    }
}
