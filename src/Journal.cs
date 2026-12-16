using System;
using System.IO;
using System.Text;
using System.Drawing;
using System.Windows.Forms;
using System.Globalization;

namespace GameNap
{
    // Event-driven only: no timers, background writer, telemetry or open file handles.
    // Call sites pass fixed event codes and enum/count values, never a raw exception
    // message, command line, title, or path. Only managed EXE basenames identify apps.
    internal static class Journal
    {
        internal const int MaxBytes = 256 * 1024;
        static readonly object Gate = new object();
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        internal static string Current { get { return Path.Combine(Settings.Dir, "GameNap.log"); } }
        internal static string Previous { get { return Path.Combine(Settings.Dir, "GameNap.1.log"); } }
        internal static int Level;
        internal static bool Failed;

        // User-readable text comes first. Keep an invariant event ID at the end
        // so a report is searchable across versions without logging private data.
        static string Description(string code)
        {
            switch (code)
            {
                case "session.start": return "启动 GameNap";
                case "session.end": return "退出 GameNap";
                case "session.failed": return "启动失败";
                case "recovery.startup": return "尝试恢复上次隐藏的窗口";
                case "ui.exception": return "界面异常";
                case "settings.save.failed": return "保存设置失败";
                case "settings.auto": return "更改自动收纳开关";
                case "settings.updated": return "更新全局设置";
                case "notification.failed": return "发送通知失败";
                case "app.detected": return "识别到应用";
                case "app.protected": return "跳过受保护的应用";
                case "app.probe.failed": return "检查应用失败";
                case "rule.added": return "添加应用规则";
                case "rule.removed": return "移除应用规则";
                case "rule.updated": return "修改应用设置";
                case "rule.toggle": return "更改应用开关";
                case "hook.mouse.failed": return "无法接管标题栏关闭按钮";
                case "hook.alt.failed": return "无法接管 Alt+F4";
                case "close.skipped": return "未接管本次关闭操作";
                case "park.begin": return "开始收纳";
                case "park.success": return "已收纳，尚未退出";
                case "park.failed": return "收纳失败";
                case "park.refused": return "不符合收纳条件";
                case "park.rollback": return "取消收纳并尝试恢复";
                case "tray.click": return "单击主托盘图标";
                case "tray.merged": return "复用主图标显示应用";
                case "tray.normal": return "切回 GameNap 图标";
                case "tray.art.failed": return "更新托盘图标失败";
                case "tray.fallback": return "改用原始应用图标";
                case "exit.requested": return "已请求应用正常退出";
                case "exit.request.failed": return "请求退出失败";
                case "restore.begin": return "开始恢复";
                case "restore.timeout": return "已解除暂停，窗口仍未显示";
                case "restore.success": return "恢复成功";
                case "restore.target_gone": return "原进程或窗口已消失";
                case "observer.ready": return "恢复助手已就绪";
                case "recovery.watchdog": return "界面异常或无响应，触发安全恢复";
                case "observer.lost": return "恢复助手已停止";
                case "trim.ok": return "已请求系统腾出内存";
                case "trim.denied": return "无法请求系统腾出内存";
                case "state.create.failed": return "无法创建安全休眠句柄";
                case "state.pause.failed": return "暂停进程失败";
                case "window.hide.failed": return "隐藏窗口失败";
                case "window.hide.timeout": return "隐藏窗口超时或窗口已变化";
                case "window.hidden": return "窗口已隐藏";
                case "batch.begin": return "开始一键收纳";
                case "batch.rediscovered": return "补充识别已启用的应用";
                case "batch.probe.failed": return "检查窗口失败";
                case "batch.excluded": return "未纳入一键收纳";
                case "batch.skipped": return "跳过此应用";
                case "batch.failed": return "一键收纳出现异常";
                case "batch.end": return "一键收纳完成";
                default: return "诊断事件";
            }
        }

        public static void Error(string code, Exception ex, Target app = null)
        {
            // Exception.Message can contain paths, usernames and third-party content.
            Write(code, app, "异常=" + ex.GetType().Name + " 错误码=0x" + ex.HResult.ToString("X8"));
        }
        public static void Write(string code, Target app = null, string fields = "", bool detail = false)
        {
            if (Level == 0 || (detail && Level < 2)) return;
            lock (Gate)
            {
                try
                {
                    string subject = app == null ? "" : "  " + Path.GetFileName(app.Path) + " (PID " + app.Pid + ")";
                    var detailText = fields.Replace("=True", "=是").Replace("=False", "=否");
                    var text = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture) + "  " + Description(code) + subject + "  " + detailText;
                    text = text.Replace('\r', ' ').Replace('\n', ' ').TrimEnd();
                    if (text.Length > 420) text = text.Substring(0, 420);
                    byte[] row = Utf8.GetBytes(text + "  [" + code + "]\r\n");
                    Directory.CreateDirectory(Settings.Dir);
                    if (File.Exists(Current) && new FileInfo(Current).Length + row.Length > MaxBytes)
                    {
                        if (File.Exists(Previous)) File.Delete(Previous);
                        File.Move(Current, Previous);
                    }
                    using (var handle = new FileStream(Current, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                        handle.Write(row, 0, row.Length);
                    Failed = false;
                }
                catch (Exception) { Failed = true; } // Never obstruct a restore.
            }
        }
        static string Tail(string name)
        {
            if (!File.Exists(name)) return "";
            using (var stream = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bool partial = stream.Length > MaxBytes;
                if (partial) stream.Seek(-MaxBytes, SeekOrigin.End);
                using (var reader = new StreamReader(stream, Utf8))
                {
                    if (partial) reader.ReadLine();
                    return reader.ReadToEnd();
                }
            }
        }
        internal static string Read()
        {
            lock (Gate)
            {
                try { return Tail(Previous) + Tail(Current); }
                catch { return "无法读取本地日志。"; }
            }
        }
        internal static bool Clear()
        {
            lock (Gate)
            {
                try
                {
                    foreach (var path in new[] { Previous, Current }) if (File.Exists(path)) File.Delete(path);
                    Failed = false;
                    return true;
                }
                catch { return false; }
            }
        }
    }

    internal static class LogViewer
    {
        internal static string Readable(string original)
        {
            // Compact presentation only, leaving the log files unchanged.
            var result = new StringBuilder(original.Length);
            using (var lines = new StringReader(original))
            {
                string line;
                while ((line = lines.ReadLine()) != null)
                {
                    if (line.Length >= 32 && line[4] == '-' && line[10] == ' ' && line[19] == '.')
                        line = line.Substring(5, 14) + "   " + line.Substring(32);
                    int code = line.LastIndexOf("  [", StringComparison.Ordinal);
                    if (code >= 0 && line.EndsWith("]", StringComparison.Ordinal)) line = line.Substring(0, code);
                    int error = line.IndexOf("  异常=", StringComparison.Ordinal);
                    int number = line.IndexOf(" 错误码=0x", StringComparison.Ordinal);
                    if (error >= 0 && number > error) line = line.Remove(error, number - error);
                    result.AppendLine(line);
                }
            }
            return result.ToString();
        }
    }
}
