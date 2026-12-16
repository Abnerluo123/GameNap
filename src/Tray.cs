using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace GameNap
{
    internal sealed partial class Manager
    {
        // The global switch governs automatic close interception, not manual actions.
        // The per-app switch is also the allowlist for manual batch actions.
        internal sealed class BatchSummary
        {
            public int Frozen, Hidden, Failed, Skipped, Already;
            public bool Announce, SaveRules;
            public string FirstProblem;
            public int Count { get { return Frozen + Hidden; } }
            public string Stats { get { return "休眠=" + Frozen + " 仅收纳=" + Hidden + " 跳过=" + Skipped + " 失败=" + Failed + " 已在托盘=" + Already; } }
            public void Problem(string reason) { if (FirstProblem == null) FirstProblem = reason; }
        }
        BatchSummary collecting;
        Icon trayLogo;
        int appliedOpacity;
        internal Record merged;
        bool paintedLightTray;
        bool updatingTray;
        const string BaseTip = "GameNap  ·  左键一键收纳，右键打开菜单";
        internal void RefreshTip(Record x)
        {
            var slot = x == merged ? root : x.Tray;
            if (slot == null || x.Sleep == null) return;
            string tip = Tip(x);
            if (slot.Text != tip) slot.Text = tip;
        }
        internal void SyncTrayArt()
        {
            if (disposed || updatingTray || collecting != null) return;
            updatingTray = true;
            try
            {
                // Never hide/delete/recreate the main notification icon. Changing
                // its image preserves Explorer's existing slot and the user's pin.
                Record next = null;
                if (S.SingleTray)
                {
                    foreach (var item in Items)
                    {
                        if (item.Sleep != null)
                        {
                            if (next != null) { next = null; break; }
                            next = item;
                        }
                        else if (item.R.Enabled && item.R.CanPark && Win.IsWindowVisible(item.T.H))
                        {
                            // Keep a one-click park action for any other running app.
                            next = null;
                            break;
                        }
                    }
                }
                bool redraw = appliedOpacity != S.Opacity || paintedLightTray != Ink.TrayLight;
                if (next != merged || redraw || trayLogo == null)
                {
                    try { UpdateArt(root, next == null ? null : GetIcon(next.R), ref trayLogo); }
                    catch (Exception ex)
                    {
                        Journal.Error("tray.art.failed", ex);
                        root.Icon = next == null ? Logo : GetIcon(next.R);
                    }
                    if (next != merged) Journal.Write(next == null ? "tray.normal" : "tray.merged", next == null ? null : next.T, "", true);
                    merged = next;
                    if (merged == null) root.Text = BaseTip;
                    else RefreshTip(merged);
                }
                foreach (var x in Items)
                {
                    if (x == merged || x.Sleep == null) { DropTray(x); continue; }
                    try
                    {
                        if (x.Tray == null) x.Tray = MakeTray(x);
                        else if (redraw) UpdateArt(x.Tray, GetIcon(x.R), ref x.TrayArt);
                    }
                    catch (Exception ex) { Journal.Error("tray.fallback", ex, x.T); }
                }
                appliedOpacity = S.Opacity;
                paintedLightTray = Ink.TrayLight;
            }
            finally { updatingTray = false; }
        }
        void UpdateArt(NotifyIcon icon, Icon source, ref Icon owned)
        {
            var next = TrayArt.Create(source, S.Opacity);
            try { icon.Icon = next; } catch { next.Dispose(); throw; }
            var old = owned;
            owned = next;
            if (old != null) old.Dispose();
        }
        internal readonly MenuItem restoreMenu = new MenuItem("选择应用恢复");
        readonly MenuItem disableCurrent = new MenuItem("恢复并停用收纳");
        readonly MenuItem exitCurrent = new MenuItem("彻底退出应用…");
        internal void FillRestoreMenu()
        {
            while (restoreMenu.MenuItems.Count > 0) restoreMenu.MenuItems[0].Dispose();
            foreach (var x in Items.Where(item => item.Sleep != null))
            {
                var item = x;
                string label = item.R.Name.Replace("&", "&&") + "  ·  " + item.Status + "  ·  " + item.T.Pid;
                restoreMenu.MenuItems.Add(label, (o,e) => Wake(item, true));
            }
            restoreMenu.Enabled = restoreMenu.MenuItems.Count != 0;
            disableCurrent.Visible = exitCurrent.Visible = merged != null;
            if (merged != null) exitCurrent.Text = "彻底退出 " + merged.R.Name.Replace("&", "&&") + "…";
        }

        internal void RootClicked(object sender, MouseEventArgs e)
        {
            // Framework NotifyIcon.WmMouseUp supplies Clicks=0 for WM_LBUTTONUP.
            // MouseClick already suppresses the second half of a double-click.
            if (disposed || quitting || e.Button != MouseButtons.Left) return;
            var target = merged;
            Journal.Write("tray.click", target == null ? null : target.T, target == null ? "操作=一键收纳" : "操作=恢复");
            if (target != null) Wake(target, true);
            else ParkAll();
        }
        internal void ParkAll()
        {
            if (disposed || quitting || collecting != null) return;
            var result = new BatchSummary();
            collecting = result;
            try
            {
                Journal.Write("batch.begin", null, "已识别=" + Items.Count);
                // Re-check visible windows on demand, including an app that just
                // opened before the regular discovery timer fired. No launcher,
                // hidden process or unrelated app can be promoted by this pass.
                if (!Demo && S.Rules.Any(r => r.Enabled && r.CanPark))
                {
                    // A game may replace its splash window without changing PID.
                    // Do not let an obsolete record consume that PID's one attempt.
                    Items.RemoveAll(i => i.Sleep == null && !busy.Contains(i.T.Pid) &&
                        (Win.Pid(i.T.H) != i.T.Pid || !Win.IsMain(i.T.H)));
                    foreach (var window in Win.Windows(0))
                    {
                        if (Items.Any(x => x.T.H == window && x.T.Pid == Win.Pid(window))) continue;
                        try
                        {
                            var t = Target.Read(window);
                            if (t == null) continue;
                            var rule = S.Find(t.Path);
                            if (rule == null || !rule.Enabled || !rule.CanPark) continue;
                            Items.Add(new Record { R = rule, T = t });
                            Journal.Write("batch.rediscovered", t);
                        }
                        catch (Exception ex) { Journal.Error("batch.probe.failed", ex); }
                    }
                }
                var seen = new HashSet<int>();
                foreach (var x in Items.ToArray())
                {
                    if (x.Sleep != null) { result.Already++; continue; }
                    if (!seen.Add(x.T.Pid)) continue;
                    if (!x.R.Enabled || !x.R.CanPark)
                    {
                        Journal.Write("batch.excluded", x.T, "原因=停用或受保护", true);
                        continue;
                    }
                    string reason = busy.Contains(x.T.Pid) ? "正在处理其他操作" : Win.Pid(x.T.H) != x.T.Pid ? "窗口已变化" :
                        !Win.IsWindowVisible(x.T.H) ? "窗口不可见" : !Win.Solo(x.T.H, x.T.Pid) ? "存在多个窗口或对话框" : null;
                    if (reason != null)
                    {
                        result.Skipped++;
                        result.Problem(x.R.Name + "：" + reason + "。");
                        Journal.Write("batch.skipped", x.T, "原因=" + reason);
                        continue;
                    }
                    // Non-interactive mode: never open an Xbox consent prompt here.
                    Park(x, false);
                }
            }
            catch (Exception ex) { result.Failed++; Journal.Error("batch.failed", ex); }
            finally { collecting = null; }
            if (result.SaveRules) Save();
            Refresh();
            Journal.Write("batch.end", null, result.Stats);
            bool warn = result.Failed + result.Skipped > 0;
            var title = result.Count == 0 ? (warn ? "本次未能收纳应用" : "没有需要收纳的应用") : "已收纳 " + result.Count + " 个应用，尚未退出";
            string text = result.Count > 0 ? result.Frozen + " 个已休眠，" + result.Hidden + " 个仍在运行。" :
                result.Already > 0 ? "已有 " + result.Already + " 个应用在托盘中。" : "右键单击 GameNap 图标，打开列表并启用要收纳的应用。";
            if (warn) text = (result.Count > 0 ? text : "") + "跳过 " + result.Skipped + " 个，失败 " + result.Failed + " 个。" + (result.FirstProblem ?? (S.Logging == 0 ? "可在设置中开启日志后重试。" : "请在设置中查看诊断日志。"));
            else if (result.Count > 0) text += merged == null ? "单击各应用的托盘图标可恢复。" : "原托盘图标已换成应用图标，单击即可恢复。";
            if (warn || result.Announce || result.Count == 0 && S.Notify != 2) Tell(title, text, warn);
            else LastMessage = title + " · " + text;
        }
    }
}
