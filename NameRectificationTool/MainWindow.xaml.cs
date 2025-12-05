using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;               // for Mouse.OverrideCursor
using WinForms = System.Windows.Forms;    // only for FolderBrowserDialog
using MessageBox = System.Windows.MessageBox;

namespace NameRectificationTool
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            tbKeyword.Text = "(C104)"; // 可調整預設
        }

        private void btnBrowse_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new WinForms.FolderBrowserDialog
            {
                Description = "選擇要處理的根資料夾",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            {
                tbRoot.Text = dlg.SelectedPath;
            }
        }

        /// <summary>
        /// 第一步：查詢（只預覽，不動檔案系統）
        /// </summary>
        private void btnSearch_Click(object sender, RoutedEventArgs e)
        {
            var keyword = tbKeyword.Text;
            var root = tbRoot.Text;

            if (string.IsNullOrWhiteSpace(keyword))
            {
                MessageBox.Show("請輸入關鍵字。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                MessageBox.Show("請選擇有效的根資料夾。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
                lvResults.Items.Clear();
                tbStatus.Text = "掃描中（遞迴）…";

                // 遞迴搜尋（固定）
                var folders = Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly) // 🔹 只抓第一層
                              .Where(path =>
                              {
                                  var name = Path.GetFileName(path);
                                  return name?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true;
                              })
                              .Select((path, idx) =>
                              {
                                  var original = Path.GetFileName(path) ?? string.Empty;
                                  var clean = RemoveKeyword(original, keyword);
                                  return new FolderResult
                                  {
                                      No = idx + 1,
                                      OriginalName = original,
                                      CleanName = clean,
                                      FullPath = path
                                  };
                              })
                              .ToList();


                foreach (var item in folders)
                    lvResults.Items.Add(item);

                tbStatus.Text = $"預覽完成。共 {folders.Count} 筆。";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"發生錯誤：{ex.Message}", "錯誤", MessageBoxButton.OK, MessageBoxImage.Error);
                tbStatus.Text = "發生錯誤。";
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        /// <summary>
        /// 第二步：實際重新命名（依目前預覽清單）
        /// </summary>
        private void btnRename_Click(object sender, RoutedEventArgs e)
        {
            if (lvResults.Items.Count == 0)
            {
                MessageBox.Show("請先執行「查詢（預覽）」產生清單。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 從現有清單建立更名計畫（使用預覽時的 CleanName）
            var items = lvResults.Items.Cast<FolderResult>().ToList();
            var plans = BuildRenamePlans(items);

            var actionable = plans.Where(p => p.ShouldRename && p.CanRename).ToList();
            if (actionable.Count == 0)
            {
                var reason = string.Join(Environment.NewLine, plans.Select(p => $"- {p.OriginalPath} => {p.Status}"));
                MessageBox.Show("沒有可更名的項目。\n" + reason, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 確認視窗（顯示前 5 筆）
            var previewTop = string.Join(Environment.NewLine, actionable.Take(5).Select(p => $"• {p.OriginalPath}\n  → {p.TargetPath}"));
            var confirm = MessageBox.Show(
                $"將更名 {actionable.Count} 個資料夾（顯示前 5 筆）：\n\n{previewTop}\n\n是否繼續？",
                "確認重新命名",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            // 實際執行（由深到淺）
            var ordered = actionable.OrderByDescending(p => p.Depth).ToList();

            int ok = 0, fail = 0, no = 1;
            var sbFail = new StringBuilder();

            try
            {
                Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
                lvResults.Items.Clear(); // 清空：改為顯示執行後結果

                foreach (var p in ordered)
                {
                    try
                    {
                        var target = EnsureUniqueTarget(p.TargetPath);
                        Directory.Move(p.OriginalPath, target);
                        ok++;

                        lvResults.Items.Add(new FolderResult
                        {
                            No = no++,
                            OriginalName = p.OriginalName,
                            CleanName = Path.GetFileName(target) ?? p.SanitizedName,
                            FullPath = target
                        });
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        sbFail.AppendLine($"[失敗] {p.OriginalPath} → {p.TargetPath}  原因：{ex.Message}");
                    }
                }
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            var summary = $"完成重新命名：成功 {ok}，失敗 {fail}";
            if (fail > 0) summary += $"\n\n{sbFail}";
            MessageBox.Show(summary, "結果", MessageBoxButton.OK,
                fail == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);

            tbStatus.Text = $"完成。成功 {ok}，失敗 {fail}";
        }

        // --- 共用工具 ---

        private static IEnumerable<string> SafeEnumerateDirectories(string root, SearchOption option)
        {
            var stack = new Stack<string>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                IEnumerable<string> subs = Array.Empty<string>();
                try
                {
                    subs = Directory.EnumerateDirectories(current);
                }
                catch
                {
                    // 忽略無法存取的節點
                }

                foreach (var s in subs)
                {
                    yield return s;
                    if (option == SearchOption.AllDirectories)
                        stack.Push(s);
                }
            }
        }

        private static List<RenamePlan> BuildRenamePlans(List<FolderResult> items)
        {
            var plans = new List<RenamePlan>();

            foreach (var r in items)
            {
                var dir = Path.GetDirectoryName(r.FullPath);
                var originalName = r.OriginalName ?? "";
                var cleaned = r.CleanName ?? "";

                // 清理為合法檔名
                var sanitized = SanitizeFileName(cleaned);
                var shouldRename = !string.Equals(originalName, sanitized, StringComparison.OrdinalIgnoreCase);

                var plan = new RenamePlan
                {
                    OriginalPath = r.FullPath,
                    OriginalName = originalName,
                    CleanName = cleaned,
                    SanitizedName = sanitized,
                    Depth = GetDepth(r.FullPath)
                };

                if (!shouldRename)
                {
                    plan.Status = "已是目標名稱，略過";
                    plan.CanRename = false;
                    plans.Add(plan);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(sanitized))
                {
                    plan.Status = "移除關鍵字後為空或無效名稱";
                    plan.CanRename = false;
                    plans.Add(plan);
                    continue;
                }

                if (dir == null)
                {
                    plan.Status = "無法解析父層路徑";
                    plan.CanRename = false;
                    plans.Add(plan);
                    continue;
                }

                var target = Path.Combine(dir, sanitized);
                plan.TargetPath = target;
                plan.ShouldRename = true;
                plan.CanRename = true;
                plan.Status = "待更名";

                plans.Add(plan);
            }

            return plans;
        }

        private static int GetDepth(string path)
        {
            var sep = Path.DirectorySeparatorChar;
            return path.Count(c => c == sep);
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;

            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (var ch in name)
            {
                if (!invalid.Contains(ch))
                    sb.Append(ch);
            }

            var s = sb.ToString().Trim();

            while (s.EndsWith(".", StringComparison.Ordinal) || s.EndsWith(" ", StringComparison.Ordinal))
                s = s.TrimEnd('.', ' ');

            return string.IsNullOrWhiteSpace(s) ? string.Empty : s;
        }

        private static string EnsureUniqueTarget(string targetPath)
        {
            if (!Directory.Exists(targetPath))
                return targetPath;

            var dir = Path.GetDirectoryName(targetPath)!;
            var name = Path.GetFileName(targetPath);

            int i = 1;
            string tryPath;
            do
            {
                var trial = $"{name} ({i})";
                tryPath = Path.Combine(dir, trial);
                i++;
            } while (Directory.Exists(tryPath));

            return tryPath;
        }

        /// <summary>
        /// 從名稱中移除關鍵字（僅字串處理，不動檔案）
        /// 例："(C104)日報", "(C104)" -> "日報"
        /// </summary>
        private static string RemoveKeyword(string folderName, string keyword)
        {
            if (string.IsNullOrEmpty(folderName) || string.IsNullOrEmpty(keyword))
                return folderName;

            // 直接移除關鍵字（不分大小寫）
            var result = folderName.Replace(keyword, "", StringComparison.OrdinalIgnoreCase);

            // 只做簡單 Trim，避免破壞原始名稱內容
            return result.Trim();
        }

    }

    public class FolderResult
    {
        public int No { get; set; }
        public string OriginalName { get; set; } = "";
        public string CleanName { get; set; } = "";
        public string FullPath { get; set; } = "";
    }

    internal class RenamePlan
    {
        public string OriginalPath { get; set; } = "";
        public string OriginalName { get; set; } = "";
        public string CleanName { get; set; } = "";
        public string SanitizedName { get; set; } = "";
        public string TargetPath { get; set; } = "";
        public bool ShouldRename { get; set; }
        public bool CanRename { get; set; }
        public string Status { get; set; } = "";
        public int Depth { get; set; }
    }
}
