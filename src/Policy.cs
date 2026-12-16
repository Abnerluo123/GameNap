using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GameNap
{
    public sealed class Rule
    {
        public string Path, Name, Source;
        public bool Enabled, Experimental, TrayOnly, Manual, Notified, Silent;
        public int Memory = -1;
        public bool IsXbox
        {
            get
            {
                return Source == "Xbox";
            }
        }

        public bool Protected
        {
            get
            {
                return Source == "Protected";
            }
        }

        public bool CanPark
        {
            get
            {
                return !Protected && (!IsXbox || Experimental) && !Policy.Blocked(Path);
            }
        }
    }

    public sealed class Settings
    {
        public bool Auto = true, Alt = true, RestoreTwin = true, Alerts = true, Start = false;
        public int Memory = 0, Notify = 0;
        public int Opacity = 85, Logging = 0;
        // Old releases enabled standard logging without asking. Do not inherit
        // that setting, and never delete existing logs during migration.
        public bool LogChoiceSaved;
        public bool SingleTray = true;
        public List<Rule> Rules = new List<Rule>();
        internal Rule Find(string path)
        {
            return Rules.FirstOrDefault(x => String.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        internal static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameNap");
        internal static string FileName
        {
            get
            {
                return Path.Combine(Dir, "settings.json");
            }
        }

        internal static Settings Read()
        {
            if (!File.Exists(FileName))
                return new Settings();
            var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FileName));
            if (s == null || s.Rules == null || s.Memory < 0 || s.Memory > 2 || s.Notify < 0 || s.Notify > 2)
                throw new InvalidDataException("配置文件格式无效");
            s.Rules.RemoveAll(r => r == null || r.Name == null || r.Path == null || r.Source == null || !Path.IsPathRooted(r.Path) || r.Memory < -1 || r.Memory > 2);
            if (!TrayArt.Levels.Contains(s.Opacity)) s.Opacity = 85;
            if (!s.LogChoiceSaved || s.Logging < 0 || s.Logging > 2) s.Logging = 0;
            // Migrate v0.1 rule values without changing opt-in or safety flags.
            foreach (var rule in s.Rules)
            {
                if (rule.Source == "保护程序") rule.Source = "Protected";
                if (rule.Source == "手动添加") rule.Source = "Manual";
                if (rule.Source == "本地游戏") rule.Source = "Local";
            }
            return s;
        }

        internal void Save()
        {
            Directory.CreateDirectory(Dir);
            LogChoiceSaved = true;
            string tmp = FileName + ".new";
            try
            {
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(FileName)) File.Replace(tmp, FileName, null);
                else File.Move(tmp, FileName);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) {} catch (UnauthorizedAccessException) {} }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal static void Login(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    key.SetValue("GameNap", "\"" + Application.ExecutablePath + "\" --login", RegistryValueKind.String);
                else
                    key.DeleteValue("GameNap", false);
            }
        }
    }

    internal sealed class Detection
    {
        public string Source;
        public bool Certain, Ask, Skip;
        public Rule NewRule(string path, bool manual)
        {
            return new Rule
            {
                Path = path,
                Name = Policy.Display(path),
                Manual = manual,
                Source = Source,
                Enabled = Certain && Source != "Xbox" && Source != "Protected"
            };
        }
    }

    internal static class Policy
    {
        static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        static readonly HashSet<string> Never = new HashSet<string>(("gamenap explorer winlogon logonui system smss csrss dwm wininit services lsass lsaiso svchost sihost ctfmon taskhostw taskmgr taskeng runtimebroker applicationframehost audiodg shellexperiencehost startmenuexperiencehost searchhost searchapp msmpeng securityhealthservice securityhealthsystray conhost dllhost rundll32 fontdrvhost winlogon smartscreen wudfhost cmd pwsh powershell regedit win32calc systemsettings credentialuibroker microsoftedgeupdate gamebar gamingservices gamingservicesnet gamebarftserver windowsinternal.composableshell.experiences.textinput.inputapp textinputhost steam steamservice steamwebhelper epicgameslauncher epicwebhelper galaxyclient galaxyclientservice xboxpcapp battle.net agent ubisoftconnect eadesktop eabackgroundservice riotclientservices riotclientux vgc vgtray easyanticheat easyanticheat_eos beservice").Split(' '), StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> NotGame = new HashSet<string>(("unity unityhub unrealEditor ue4editor godot blender code devenv chrome msedge firefox discord obs64 teams wechat slack spotify vlc java javaw msedgewebview2 cefsharp.browsersubprocess unitycrashhandler64 crashreportclient crashpad_handler launcher setup uninstall unins000 wallpaper32 wallpaper64").Split(' '), StringComparer.OrdinalIgnoreCase);
        static readonly string[] Guards =
        {
            "EasyAntiCheat",
            "EasyAntiCheat_EOS",
            "EasyAntiCheat.exe",
            "EasyAntiCheat_EOS.exe",
            "EasyAntiCheat_x64.dll",
            "start_protected_game.exe",
            "BattlEye",
            "BEClient_x64.dll",
            "BEClient.dll",
            "BEService.exe",
            "ACE-BASE.sys",
            "AntiCheatExpert",
            "AntiCheat",
            "XIGNCODE",
            "xigncode3",
            "nProtect",
            "EAAntiCheat.GameServiceLauncher.exe",
            "vgk.sys",
            "FACEIT_AC"
        };
        static readonly string[] KnownGuards =
        {
            "eldenring",
            "fortniteclient-win64-shipping",
            "valorant-win64-shipping",
            "valorant",
            "r5apex",
            "r5apex_dx12",
            "destiny2",
            "rainbowsix",
            "cs2",
            "league of legends",
            "overwatch",
            "tslgame",
            "cod",
            "cod22",
            "cod23",
            "genshinimpact",
            "yuanshen",
            "starrail",
            "bf2042",
            "rustclient",
            "escapefromtarkov",
            "gta5_be",
            "helldivers2"
        };
        public static bool Blocked(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || String.Equals(path, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                return true;
            string n = Path.GetFileNameWithoutExtension(path);
            return Never.Contains(n) || n.StartsWith("GameNap.", StringComparison.OrdinalIgnoreCase) || n.IndexOf("anticheat", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string Display(string path)
        {
            string n = Path.GetFileNameWithoutExtension(path);
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                string name = info.ProductName;
                if (!String.IsNullOrWhiteSpace(name) && name.Length <= 70 && name != "UE4Game" && name != "UE5" && name != "Unreal Engine" && name != "Unity Player" && !name.Contains("\n"))
                    return name.Trim();
            }
            catch
            {
            }

            return n;
        }

        static bool Any(string dir, string[] entries)
        {
            foreach (string item in entries)
            {
                string f = Path.Combine(dir, item);
                if (File.Exists(f) || Directory.Exists(f))
                    return true;
            }

            return false;
        }

        public static Detection Detect(string path, bool packaged)
        {
            if (Blocked(path))
                return new Detection
                {
                    Skip = true,
                    Source = "System"
                };
            string low = path.ToLowerInvariant(), n = Path.GetFileNameWithoutExtension(low), dir = Path.GetDirectoryName(path);
            bool xbox = low.Contains(@"\xboxgames\") || low.Contains(@"\modifiablewindowsapps\") || low.Contains(@"\msixvc\");
            bool anti = KnownGuards.Contains(n) || n.EndsWith("_be") || n.EndsWith("_eac");
            bool steam = low.Contains(@"\steamapps\common\"), epic = false, gog = false, hasApi = false, engine = n.EndsWith("-shipping") || File.Exists(Path.Combine(dir, "UnityPlayer.dll")) && Directory.Exists(Path.Combine(dir, n + "_Data")) || File.Exists(Path.Combine(dir, n + ".pck")) || File.Exists(Path.Combine(dir, "data.win")) || File.Exists(Path.Combine(dir, "GameAssembly.dll"));
            bool utility = NotGame.Contains(n) || n.Contains("launcher") || n.Contains("crashreport") || n.Contains("editor") || n.Contains("updater") || n.Contains("helper") || low.Contains(@"\_commonredist\");
            bool packagedStore = packaged || low.Contains(@"\windowsapps\");
            string d = dir;
            for (int i = 0; i < 6 && d != null && d.Length > 3; i++, d = Path.GetDirectoryName(d))
            {
                string dn = Path.GetFileName(d).ToLowerInvariant();
                if (dn == "common" || dn == "program files" || dn == "program files (x86)" || dn == "users" || dn == "desktop" || dn == "downloads" || dn == "appdata" || dn == "steamapps" || dn == "windowsapps")
                    break;
                xbox |= File.Exists(Path.Combine(d, "MicrosoftGame.config"));
                if (i == 0 || steam || xbox || engine || packagedStore)
                    anti |= Any(d, Guards);
                if (i <= 2)
                {
                    hasApi |= File.Exists(Path.Combine(d, "steam_api64.dll")) || File.Exists(Path.Combine(d, "steam_api.dll"));
                }

                epic |= Directory.Exists(Path.Combine(d, ".egstore"));
                gog |= File.Exists(Path.Combine(d, "goggame.dll")) || File.Exists(Path.Combine(d, "Galaxy64.dll"));
                if (i > 0 && !engine && !steam && !xbox && !packagedStore)
                    break;
            }

            if (anti)
                return new Detection
                {
                    Source = "Protected",
                    Skip = true
                };
            if (steam || epic || gog)
                packagedStore = low.Contains(@"\windowsapps\"); // A child may inherit a launcher package identity.
            if (xbox || packagedStore && engine)
                return new Detection
                {
                    Source = "Xbox"
                };
            if (utility || packagedStore)
                return new Detection
                {
                    Source = "Manual",
                    Skip = true
                };
            bool platform = steam || epic || gog;
            bool high = platform && (engine || hasApi) && !n.StartsWith("unins");
            return new Detection
            {
                Source = steam ? "Steam" : epic ? "Epic" : gog ? "GOG" : engine || hasApi ? "Local" : "Manual",
                Certain = high,
                Ask = !high && (platform || engine || hasApi)
            };
        }

        public static void Recheck(Rule r, Detection d)
        {
            if (d.Source == "Protected")
            {
                r.Source = d.Source;
                r.Enabled = false;
                r.Experimental = false;
            }
            else if (d.Source == "Xbox" && !r.IsXbox)
            {
                r.Source = d.Source;
                r.Enabled = false;
                r.Experimental = false;
            }
        }

        public static bool PermitXbox(Rule r, IWin32Window owner)
        {
            if (!r.IsXbox || r.Experimental)
                return true;
            if (MessageBox.Show(owner, "Xbox / 微软商店游戏尚未测试，收纳可能导致断线、闪退或丢失进度。请先存档。\n\n要为此游戏启用实验功能吗？\n" + r.Name, "Xbox 游戏尚未测试", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return false;
            r.Experimental = true;
            return true;
        }
    }
}
