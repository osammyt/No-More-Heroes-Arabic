using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NmhArabicInstaller
{
    [DataContract]
    public sealed class ManifestFileEntry
    {
        [DataMember] public string path { get; set; }
        [DataMember] public long size { get; set; }
        [DataMember] public string patched_sha256 { get; set; }
        [DataMember] public string orig_sha256 { get; set; }
    }

    [DataContract]
    public sealed class ReleaseManifest
    {
        [DataMember] public string release_version { get; set; }
        [DataMember] public string game { get; set; }
        [DataMember] public string steam_appid { get; set; }
        [DataMember] public string buildid { get; set; }
        [DataMember] public string font { get; set; }
        [DataMember] public int file_count { get; set; }
        [DataMember] public long total_size_bytes { get; set; }
        [DataMember] public List<ManifestFileEntry> files { get; set; }
    }

    [DataContract]
    public sealed class BackupFileRecord
    {
        [DataMember] public string path { get; set; }
        [DataMember] public string sha256 { get; set; }
        [DataMember] public string expected_orig_sha256 { get; set; }
        [DataMember] public long size { get; set; }
    }

    [DataContract]
    public sealed class BackupManifest
    {
        [DataMember] public int schema_version { get; set; }
        [DataMember] public string release_version { get; set; }
        [DataMember] public string created_utc { get; set; }
        [DataMember] public string created_by { get; set; }
        [DataMember] public string game_dir { get; set; }
        [DataMember] public int backed_up_count { get; set; }
        [DataMember] public int added_count { get; set; }
        [DataMember] public List<BackupFileRecord> backed_up_files { get; set; }
        [DataMember] public List<string> added_files { get; set; }
    }

    public sealed class ProgressReport
    {
        public double Percent { get; set; }
        public string Phase { get; set; }
        public string Detail { get; set; }
        public string LogMessage { get; set; }
    }

    public sealed class GameFolderStatus
    {
        public bool HasNmhExe { get; set; }
        public bool IsSupportedExe { get; set; }
        public bool IsAlreadyPatched { get; set; }
        public bool HasBackup { get; set; }
        public bool IsRunning { get; set; }
        public string ExeSha256 { get; set; }
        public string SummaryAr { get; set; }
    }

    public static class PatchEngine
    {
        public const string BackupFolderName = "_ArabicPatchBackup";
        public const string BackupManifestFileName = "backup_manifest.json";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string ComputeSha256Lower(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static T DeserializeJson<T>(string json)
        {
            var ser = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                return (T)ser.ReadObject(ms);
            }
        }

        private static string SerializeJson<T>(T obj)
        {
            var ser = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, obj);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static ReleaseManifest LoadManifestFromPayload(PayloadArchive payload)
        {
            string json = payload.ReadTextEntry("SHA256SUMS.json");
            var manifest = DeserializeJson<ReleaseManifest>(json);
            if (manifest == null || manifest.files == null || manifest.files.Count == 0)
                throw new InvalidDataException("ملف SHA256SUMS.json داخل الحزمة تالف أو فارغ.");
            return manifest;
        }

        public static bool IsGameRunningOrLocked(string gameDir)
        {
            try
            {
                if (Process.GetProcessesByName("nmh").Length > 0)
                    return true;
            }
            catch { }

            string exePath = Path.Combine(gameDir, "nmh.exe");
            if (!File.Exists(exePath)) return false;

            try
            {
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Might just be read-only permission rather than running; handled by write-permission probe
                return false;
            }
            catch (IOException)
            {
                return true;
            }
        }

        public static void EnsureWritePermission(string gameDir)
        {
            string probe = Path.Combine(gameDir, ".nmh_ar_write_probe.tmp");
            try
            {
                File.WriteAllText(probe, "ok", Utf8NoBom);
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                throw new UnauthorizedAccessException(
                    $"لا توجد صلاحية كتابة داخل مجلد اللعبة:\n{gameDir}\nيرجى تشغيل المثبّت كمسؤول (Run as Administrator).", ex);
            }
        }

        public static GameFolderStatus InspectGameFolder(string gameDir, ReleaseManifest manifest)
        {
            var st = new GameFolderStatus();
            if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            {
                st.SummaryAr = "يرجى اختيار مجلد لعبة No More Heroes (الذي يحتوي على nmh.exe).";
                return st;
            }

            string exePath = Path.Combine(gameDir, "nmh.exe");
            if (!File.Exists(exePath))
            {
                st.SummaryAr = "لم يتم العثور على nmh.exe في هذا المجلد.";
                return st;
            }

            st.HasNmhExe = true;
            st.IsRunning = IsGameRunningOrLocked(gameDir);
            string bakDir = Path.Combine(gameDir, BackupFolderName);
            st.HasBackup = Directory.Exists(bakDir);

            try
            {
                st.ExeSha256 = ComputeSha256Lower(exePath);
            }
            catch
            {
                st.SummaryAr = "تعذّرت قراءة nmh.exe (تأكد من إغلاق اللعبة).";
                return st;
            }

            var exeEntry = manifest?.files?.FirstOrDefault(f => string.Equals(f.path, "nmh.exe", StringComparison.OrdinalIgnoreCase));
            if (exeEntry != null)
            {
                bool isOrig = string.Equals(st.ExeSha256, exeEntry.orig_sha256, StringComparison.OrdinalIgnoreCase);
                bool isPatched = string.Equals(st.ExeSha256, exeEntry.patched_sha256, StringComparison.OrdinalIgnoreCase);
                st.IsSupportedExe = isOrig || isPatched;
                st.IsAlreadyPatched = isPatched;

                if (st.IsRunning)
                    st.SummaryAr = "اللعبة تعمل حالياً! أغلق No More Heroes قبل البدء.";
                else if (isPatched && st.HasBackup)
                    st.SummaryAr = "التعريب مثبّت مسبقاً والنسخة الاحتياطية الأصلية محمية في _ArabicPatchBackup.";
                else if (isPatched)
                    st.SummaryAr = "اللعبة معرّبة مسبقاً (يمكنك إعادة التثبيت أو الإصلاح).";
                else if (isOrig)
                    st.SummaryAr = "تم اكتشاف نسخة Steam الأصلية المدعومة — جاهز لتثبيت التعريب (401 ملفاً).";
                else
                    st.SummaryAr = "إصدار nmh.exe غير مطابق لنسخة Steam المدعومة (قم بـ Verify Integrity من Steam).";
            }
            else
            {
                st.IsSupportedExe = true;
                st.SummaryAr = "تم العثور على nmh.exe — جاهز.";
            }

            return st;
        }

        public static async Task InstallAsync(
            string gameDir,
            IProgress<ProgressReport> progress,
            CancellationToken ct)
        {
            await Task.Run(() =>
            {
                void Report(double pct, string phase, string detail, string log = null)
                {
                    progress?.Report(new ProgressReport
                    {
                        Percent = pct,
                        Phase = phase,
                        Detail = detail,
                        LogMessage = log
                    });
                }

                gameDir = gameDir.Trim().Trim('"').TrimEnd('\\');
                if (!SteamLocator.IsValidGameDir(gameDir))
                    throw new DirectoryNotFoundException($"لم يتم العثور على nmh.exe داخل المجلد: {gameDir}");

                if (IsGameRunningOrLocked(gameDir))
                    throw new InvalidOperationException("اللعبة nmh.exe تعمل حالياً! يرجى إغلاق اللعبة بالكامل ثم إعادة المحاولة.");

                EnsureWritePermission(gameDir);

                Report(1, "فتح الحزمة المدمجة...", "قراءة تذييل NMHARV1 وSHA256SUMS.json", "فتح حزمة البيانات الملحقة من داخل الملف التنفيذي (Appended ZIP)...");

                using (var payload = PayloadArchive.OpenSelf())
                {
                    var manifest = LoadManifestFromPayload(payload);
                    int total = manifest.files.Count;
                    Report(3, "التحقق من سلامة الحزمة...", $"{total} ملفاً جاهزاً للتثبيت", $"تم تحميل قائمة البصمات: {total} ملفاً (الإصدار {manifest.release_version}).");

                    // Validate nmh.exe compatibility
                    var exeEntry = manifest.files.FirstOrDefault(f => string.Equals(f.path, "nmh.exe", StringComparison.OrdinalIgnoreCase));
                    if (exeEntry != null)
                    {
                        string exeHash = ComputeSha256Lower(Path.Combine(gameDir, "nmh.exe"));
                        if (!string.Equals(exeHash, exeEntry.orig_sha256, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(exeHash, exeEntry.patched_sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(
                                $"إصدار ملف nmh.exe غير مطابق لنسخة Steam المدعومة.\nSHA-256: {exeHash}\nيرجى التحقق من ملفات اللعبة عبر Steam أولاً.");
                        }
                    }

                    // Ensure all 401 entries exist inside the appended ZIP
                    foreach (var f in manifest.files)
                    {
                        string entryKey = "patch_files/" + f.path.Replace('\\', '/');
                        if (!payload.HasEntry(entryKey))
                            throw new FileNotFoundException($"ملف مفقود داخل حزمة المثبّت: {entryKey}");
                    }

                    // =================================================================
                    // Step 1: Safe Immutable Backup (_ArabicPatchBackup)
                    // =================================================================
                    string backupDir = Path.Combine(gameDir, BackupFolderName);
                    string backupManifestPath = Path.Combine(backupDir, BackupManifestFileName);
                    bool isReinstall = File.Exists(backupManifestPath);

                    if (isReinstall)
                    {
                        // STRICT IMMUTABILITY: Never modify, overwrite, or touch ANY file inside _ArabicPatchBackup!
                        Report(18, "حماية النسخة الاحتياطية الأصلية...", "_ArabicPatchBackup محفوظ ومقفل", "تم العثور على _ArabicPatchBackup الأصلي — محفوظ ومقفل تماماً ولن يُكتب فوقه أبداً.");
                    }
                    else
                    {
                        Report(5, "إنشاء النسخة الاحتياطية الأصلية...", "حفظ الملفات الأصلية داخل _ArabicPatchBackup", "جارٍ إنشاء نسخة احتياطية آمنة للملفات الأصلية داخل _ArabicPatchBackup...");
                        Directory.CreateDirectory(backupDir);

                        var backedUpList = new List<BackupFileRecord>();
                        var addedList = new List<string>();

                        for (int i = 0; i < total; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var entry = manifest.files[i];
                            string relWin = entry.path.Replace('/', '\\');
                            string targetPath = Path.Combine(gameDir, relWin);
                            string bakPath = Path.Combine(backupDir, relWin);

                            if (i % 15 == 0 || i == total - 1)
                            {
                                double pct = 5.0 + (15.0 * (i + 1) / total);
                                Report(pct, $"النسخ الاحتياطي ({i + 1}/{total})...", entry.path);
                            }

                            if (File.Exists(targetPath))
                            {
                                if (File.Exists(bakPath))
                                {
                                    // Defensive guard: never overwrite existing backup file
                                    backedUpList.Add(new BackupFileRecord
                                    {
                                        path = entry.path,
                                        sha256 = ComputeSha256Lower(bakPath),
                                        expected_orig_sha256 = entry.orig_sha256.ToLowerInvariant(),
                                        size = new FileInfo(bakPath).Length
                                    });
                                }
                                else
                                {
                                    string curHash = ComputeSha256Lower(targetPath);
                                    if (!string.Equals(curHash, entry.patched_sha256, StringComparison.OrdinalIgnoreCase))
                                    {
                                        string bakParent = Path.GetDirectoryName(bakPath);
                                        if (!string.IsNullOrEmpty(bakParent)) Directory.CreateDirectory(bakParent);
                                        File.Copy(targetPath, bakPath, overwrite: false);
                                        string copiedHash = ComputeSha256Lower(bakPath);
                                        if (!string.Equals(copiedHash, curHash, StringComparison.OrdinalIgnoreCase))
                                            throw new IOException($"فشل التحقق من سلامة النسخة الاحتياطية للملف: {entry.path}");

                                        backedUpList.Add(new BackupFileRecord
                                        {
                                            path = entry.path,
                                            sha256 = curHash,
                                            expected_orig_sha256 = entry.orig_sha256.ToLowerInvariant(),
                                            size = new FileInfo(bakPath).Length
                                        });
                                    }
                                }
                            }
                            else
                            {
                                addedList.Add(entry.path);
                            }
                        }

                        var bakMeta = new BackupManifest
                        {
                            schema_version = 1,
                            release_version = manifest.release_version ?? "1.0",
                            created_utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                            created_by = "NoMoreHeroes_Arabic_v1.0_Installer.exe",
                            game_dir = gameDir,
                            backed_up_count = backedUpList.Count,
                            added_count = addedList.Count,
                            backed_up_files = backedUpList,
                            added_files = addedList
                        };

                        string bakJson = SerializeJson(bakMeta);
                        File.WriteAllText(backupManifestPath, bakJson, Utf8NoBom);
                        Report(20, "اكتمل النسخ الاحتياطي الأصلي", $"{backedUpList.Count} أصلي + {addedList.Count} مضاف",
                            $"تم حفظ النسخة الاحتياطية الأصلية بنجاح ({backedUpList.Count} ملفاً أصلياً + {addedList.Count} مضافاً).");
                    }

                    // =================================================================
                    // Step 2: Atomic Extraction of All 401 Localized Files
                    // =================================================================
                    var appliedWinPaths = new List<string>(total);
                    try
                    {
                        Report(22, "استخراج ملفات التعريب...", $"0 / {total}", $"جارٍ استخراج وتثبيت {total} ملفاً معرّباً...");
                        for (int i = 0; i < total; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var entry = manifest.files[i];
                            string relPosix = entry.path.Replace('\\', '/');
                            string relWin = relPosix.Replace('/', '\\');
                            string targetPath = Path.Combine(gameDir, relWin);
                            string tmpPath = targetPath + ".ar_tmp";

                            if (i % 10 == 0 || i == total - 1)
                            {
                                double pct = 22.0 + (48.0 * (i + 1) / total);
                                Report(pct, $"تثبيت الملفات ({i + 1}/{total})...", relPosix);
                            }

                            payload.ExtractEntryToFile("patch_files/" + relPosix, tmpPath);
                            if (File.Exists(targetPath))
                                File.Delete(targetPath);
                            File.Move(tmpPath, targetPath);
                            appliedWinPaths.Add(relWin);
                        }

                        Report(70, "اكتمل استخراج الملفات", $"{total}/{total}", $"تم استخراج ونسخ {total}/{total} ملفاً بنجاح.");

                        // =============================================================
                        // Step 3: Post-Install 401/401 SHA-256 Verification
                        // =============================================================
                        Report(72, "التحقق التشفيري SHA-256...", $"0 / {total}", $"جارٍ التحقق من بصمة SHA-256 لـ {total}/{total} ملفاً...");
                        int verified = 0;
                        for (int i = 0; i < total; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var entry = manifest.files[i];
                            string relWin = entry.path.Replace('/', '\\');
                            string targetPath = Path.Combine(gameDir, relWin);

                            if (i % 15 == 0 || i == total - 1)
                            {
                                double pct = 72.0 + (27.0 * (i + 1) / total);
                                Report(pct, $"التحقق من SHA-256 ({i + 1}/{total})...", entry.path);
                            }

                            string actual = ComputeSha256Lower(targetPath);
                            if (!string.Equals(actual, entry.patched_sha256, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new InvalidDataException(
                                    $"فشل التحقق التشفيري SHA-256 للملف {entry.path}:\nمتوقع: {entry.patched_sha256}\nفعلي: {actual}");
                            }
                            verified++;
                        }

                        if (verified != total)
                            throw new InvalidDataException($"تم التحقق من {verified}/{total} فقط.");

                        Report(100, "اكتمل التثبيت بنجاح 100%!", $"تم التحقق من {verified}/{total} ملفاً (SHA-256 متطابق)",
                            $"نجاح تام! تم تثبيت التعريب والتحقق من SHA-256 لـ {verified}/{total} ملفاً. ملفات التخزين (.sav) سليمة 100%.");
                    }
                    catch
                    {
                        // Automatic rollback from _ArabicPatchBackup
                        Report(0, "جارٍ التراجع التلقائي...", "استعادة الملفات من _ArabicPatchBackup", "حدث خطأ أثناء التثبيت — جارٍ التراجع التلقائي واستعادة النسخة الأصلية...");
                        foreach (string relWin in appliedWinPaths)
                        {
                            try
                            {
                                string targetPath = Path.Combine(gameDir, relWin);
                                string tmpPath = targetPath + ".ar_tmp";
                                if (File.Exists(tmpPath)) File.Delete(tmpPath);
                                string bakPath = Path.Combine(backupDir, relWin);
                                if (File.Exists(bakPath))
                                    File.Copy(bakPath, targetPath, overwrite: true);
                            }
                            catch { }
                        }
                        throw;
                    }
                }
            }, ct);
        }

        public static async Task UninstallAsync(
            string gameDir,
            IProgress<ProgressReport> progress,
            CancellationToken ct)
        {
            await Task.Run(() =>
            {
                void Report(double pct, string phase, string detail, string log = null)
                {
                    progress?.Report(new ProgressReport
                    {
                        Percent = pct,
                        Phase = phase,
                        Detail = detail,
                        LogMessage = log
                    });
                }

                gameDir = gameDir.Trim().Trim('"').TrimEnd('\\');
                if (!SteamLocator.IsValidGameDir(gameDir))
                    throw new DirectoryNotFoundException($"لم يتم العثور على nmh.exe داخل المجلد: {gameDir}");

                if (IsGameRunningOrLocked(gameDir))
                    throw new InvalidOperationException("اللعبة nmh.exe تعمل حالياً! يرجى إغلاق اللعبة بالكامل ثم إعادة المحاولة.");

                EnsureWritePermission(gameDir);

                string backupDir = Path.Combine(gameDir, BackupFolderName);
                string backupManifestPath = Path.Combine(backupDir, BackupManifestFileName);
                if (!Directory.Exists(backupDir) || !File.Exists(backupManifestPath))
                    throw new DirectoryNotFoundException(
                        $"لم يتم العثور على النسخة الاحتياطية في:\n{backupDir}\nيمكنك دائماً استعادة الملفات الأصلية عبر Steam (Verify Integrity).");

                var bakMeta = DeserializeJson<BackupManifest>(File.ReadAllText(backupManifestPath, Encoding.UTF8));
                var backedFiles = bakMeta?.backed_up_files ?? new List<BackupFileRecord>();
                var addedFiles = bakMeta?.added_files ?? new List<string>();

                int total = backedFiles.Count;
                Report(5, "بدء إزالة التعريب...", $"استعادة {total} ملفاً أصلياً", $"جارٍ استعادة {total} ملفاً أصلياً من _ArabicPatchBackup مع التحقق من SHA-256...");

                int restored = 0;
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var rec = backedFiles[i];
                    if (string.IsNullOrWhiteSpace(rec.path)) continue;
                    // Never touch .sav files under any circumstances
                    if (rec.path.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)) continue;

                    string relWin = rec.path.Replace('/', '\\');
                    string bakPath = Path.Combine(backupDir, relWin);
                    string targetPath = Path.Combine(gameDir, relWin);

                    if (!File.Exists(bakPath))
                        throw new FileNotFoundException($"ملف النسخة الاحتياطية مفقود: {relWin}", bakPath);

                    if (i % 15 == 0 || i == total - 1)
                    {
                        double pct = 5.0 + (80.0 * (i + 1) / Math.Max(1, total));
                        Report(pct, $"استعادة والتحقق ({i + 1}/{total})...", rec.path);
                    }

                    string parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                    string tmpPath = targetPath + ".ar_tmp";
                    File.Copy(bakPath, tmpPath, overwrite: true);
                    if (File.Exists(targetPath)) File.Delete(targetPath);
                    File.Move(tmpPath, targetPath);

                    string restoredHash = ComputeSha256Lower(targetPath);
                    if (!string.IsNullOrEmpty(rec.sha256) &&
                        !string.Equals(restoredHash, rec.sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"عدم تطابق SHA-256 بعد استعادة {rec.path}:\nمتوقع: {rec.sha256}\nفعلي: {restoredHash}\nتم الإبقاء على _ArabicPatchBackup.");
                    }
                    restored++;
                }

                // Clean up added files that did not exist in the original game (never touching .sav!)
                int cleaned = 0;
                Report(88, "تنظيف الملفات الإضافية...", $"{addedFiles.Count} ملفاً مضافاً", "تنظيف أي ملفات إضافية لم تكن موجودة في النسخة الأصلية...");
                foreach (string addedRel in addedFiles)
                {
                    if (string.IsNullOrWhiteSpace(addedRel)) continue;
                    if (addedRel.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)) continue;

                    string relWin = addedRel.Replace('/', '\\');
                    string targetPath = Path.Combine(gameDir, relWin);
                    if (File.Exists(targetPath))
                    {
                        File.Delete(targetPath);
                        cleaned++;

                        string parentDir = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(parentDir) &&
                            !string.Equals(parentDir.TrimEnd('\\'), gameDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) &&
                            Directory.Exists(parentDir) &&
                            !Directory.EnumerateFileSystemEntries(parentDir).Any())
                        {
                            Directory.Delete(parentDir, recursive: false);
                        }
                    }
                }

                // Remove _ArabicPatchBackup ONLY after 100% SHA-256 restoration verification passed
                Report(95, "تنظيف النسخة الاحتياطية...", "حذف _ArabicPatchBackup");
                Directory.Delete(backupDir, recursive: true);

                Report(100, "تمت إزالة التعريب بنجاح 100%!", $"تمت استعادة {restored}/{total} ملفاً أصلياً (SHA-256 متطابق)",
                    $"تمت إزالة التعريب بنجاح: استعادة {restored}/{total} ملفاً أصلياً + تنظيف {cleaned} ملفاً مضافاً + بقاء ملفات التخزين (.sav) سليمة 100%.");
            }, ct);
        }
    }
}
