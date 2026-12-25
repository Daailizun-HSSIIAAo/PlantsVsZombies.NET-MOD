using Android.App;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;
using Android.Views;
using Microsoft.Xna.Framework;
using Newtonsoft.Json.Linq;
using System;

namespace DotNETPvZ_Android
{
    [Activity(
        Label = "@string/app_name",
        MainLauncher = true,
        Icon = "@drawable/icon",
        AlwaysRetainTaskState = true,
        LaunchMode = LaunchMode.SingleInstance,
        Immersive = true,
        MultiProcess = true,
        ScreenOrientation = ScreenOrientation.SensorLandscape,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.ScreenSize
    )]
    public class Activity1 : MonoGame.IMEHelper.AndroidGameActivityIME//AndroidGameActivity
    {
        private Sexy.Main _game;
        private View _view;

        protected override void OnCreate(Bundle bundle)
        {
            base.OnCreate(bundle);

            // MOD 系统：首次启动（或 APK 升级）时把 APK 内置的 MOD 解压到应用外部文件目录，
            // 之后与外置 MOD 一起由 ModLoader 统一扫描加载（不可用时回落内部目录）。
            // 外置推送方式见 tools\deploy_mods_android.ps1；日志镜像到 logcat（tag PVZ-MOD）。
            string modsBase = GetModsBaseDirectory();
            string modsDir = System.IO.Path.Combine(modsBase, Lawn.Modding.ModLoader.ModsFolderName);
            try
            {
                // 首启即创建 MOD 根目录（应用属主），便于外部推送
                System.IO.Directory.CreateDirectory(modsDir);
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(modsBase, "ResourcePacks"));
            }
            catch
            {
            }
            LogcatTextWriter modLog = new LogcatTextWriter();
            ExtractBundledMods(modsDir, modLog);
            // 预补丁 IL 的 MOD 程序集引用在 LoadMods JIT 编译期解析：钩子必须先于 LoadMods 安装
            // 并告知 MOD 目录，使钩子能独立按名加载
            Lawn.Modding.ModLoader.ConfigureAndroidModLoading(modsDir);
            Lawn.Modding.ModLoader.LoadMods(modsBase, modLog);

            _game = new Sexy.Main();
            _view = _game.Services.GetService(typeof(View)) as View;
            _view.SystemUiVisibility = (StatusBarVisibility)SystemUiFlags.Fullscreen;//| (StatusBarVisibility)SystemUiFlags.HideNavigation | (StatusBarVisibility)SystemUiFlags.ImmersiveSticky;

            SetContentView(_view);
            _game.Run();
            

        }

        /// <summary>MOD 根目录：外部文件目录（/sdcard/Android/data/&lt;pkg&gt;/files），不可用时回落内部目录。</summary>
        private static string GetModsBaseDirectory()
        {
            Android.Content.Context context = Android.App.Application.Context;
            Java.IO.File external = context.GetExternalFilesDir(null);
            if (external != null)
            {
                return external.AbsolutePath;
            }
            return context.FilesDir.AbsolutePath;
        }

        /// <summary>
        /// 把 APK Assets/Mods/ 下随包内置的 MOD 解压到应用 MOD 目录。
        /// 仅在首次启动或 APK 内置版本变化时解压；保留用户 mod_config.ini 与外置 MOD，
        /// 若用户在其它目录已安装同 id 的外置 MOD 则跳过对应内置副本，避免 id 重复拒载。
        /// </summary>
        private static void ExtractBundledMods(string theModsDir, System.IO.TextWriter log)
        {
            const string assetRoot = "Mods";
            const string versionFile = "bundled_version.txt";
            AssetManager assets = Android.App.Application.Context.Assets;
            if (assets == null) return;

            string apkVersion = null;
            try
            {
                using (System.IO.Stream s = assets.Open(assetRoot + "/" + versionFile))
                using (System.IO.StreamReader r = new System.IO.StreamReader(s))
                {
                    apkVersion = (r.ReadToEnd() ?? string.Empty).Trim();
                }
            }
            catch
            {
            }
            if (string.IsNullOrEmpty(apkVersion)) return;

            string installedVersionPath = System.IO.Path.Combine(theModsDir, versionFile);
            string installedVersion = null;
            try
            {
                if (System.IO.File.Exists(installedVersionPath))
                {
                    installedVersion = System.IO.File.ReadAllText(installedVersionPath).Trim();
                }
            }
            catch
            {
            }
            bool upgrade = installedVersion != apkVersion;

            string[] bundledEntries;
            try
            {
                bundledEntries = assets.List(assetRoot);
            }
            catch (Exception ex)
            {
                log.WriteLine("[PVZ-MOD] 读取 APK 内置 MOD 列表失败: " + ex.Message);
                return;
            }
            if (bundledEntries == null || bundledEntries.Length == 0) return;

            // 版本未变且所有内置目录都在时直接跳过，避免每次启动重复解压
            if (!upgrade)
            {
                bool allPresent = true;
                foreach (string entry in bundledEntries)
                {
                    if (entry.IndexOf('.') >= 0) continue;
                    if (!System.IO.Directory.Exists(System.IO.Path.Combine(theModsDir, entry)))
                    {
                        allPresent = false;
                        break;
                    }
                }
                if (allPresent)
                {
                    log.WriteLine("[PVZ-MOD] 内置 MOD 已是当前 APK 版本 " + apkVersion + "，跳过解压");
                    return;
                }
            }

            // 记录设备侧已有外置 MOD 的目录名 -> mod.json id，用于同 id 冲突避让
            System.Collections.Generic.Dictionary<string, string> deviceIds =
                new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string dir in System.IO.Directory.GetDirectories(theModsDir))
                {
                    string manifest = System.IO.Path.Combine(dir, "mod.json");
                    if (!System.IO.File.Exists(manifest)) continue;
                    try
                    {
                        string id = ReadModId(JObject.Parse(System.IO.File.ReadAllText(manifest)));
                        if (!string.IsNullOrEmpty(id)) deviceIds[System.IO.Path.GetFileName(dir)] = id;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            foreach (string entry in bundledEntries)
            {
                if (entry.IndexOf('.') >= 0) continue; // bundled_version.txt 等非目录条目
                string assetDir = assetRoot + "/" + entry;
                string bundledId = null;
                try
                {
                    using (System.IO.Stream s = assets.Open(assetDir + "/mod.json"))
                    using (System.IO.StreamReader r = new System.IO.StreamReader(s))
                    {
                        bundledId = ReadModId(JObject.Parse(r.ReadToEnd()));
                    }
                }
                catch
                {
                }
                if (string.IsNullOrEmpty(bundledId)) continue;

                bool replacedByExternal = false;
                foreach (System.Collections.Generic.KeyValuePair<string, string> kv in deviceIds)
                {
                    if (!string.Equals(kv.Key, entry, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(kv.Value, bundledId, StringComparison.OrdinalIgnoreCase))
                    {
                        replacedByExternal = true;
                        break;
                    }
                }
                if (replacedByExternal)
                {
                    log.WriteLine("[PVZ-MOD] 保留外置 MOD " + bundledId + "（跳过内置 " + entry + "）");
                    continue;
                }

                string targetDir = System.IO.Path.Combine(theModsDir, entry);
                if (!upgrade && System.IO.Directory.Exists(targetDir)) continue;
                try
                {
                    // 升级时清空旧内置目录，避免已移除的旧 DLL/资源残留；玩家配置单独保留
                    if (upgrade && System.IO.Directory.Exists(targetDir)) CleanBundledDirectory(targetDir);
                    ExtractAssetDirectory(assets, assetDir, targetDir, log);
                    log.WriteLine("[PVZ-MOD] 已解压内置 MOD " + bundledId + " -> " + entry);
                }
                catch (Exception ex)
                {
                    log.WriteLine("[PVZ-MOD] 解压内置 MOD 失败 " + entry + ": " + ex.Message);
                }
            }

            try
            {
                System.IO.File.WriteAllText(installedVersionPath, apkVersion);
            }
            catch
            {
            }
        }

        private static void CleanBundledDirectory(string theTargetDir)
        {
            string configPath = System.IO.Path.Combine(theTargetDir, "mod_config.ini");
            string configBackup = null;
            if (System.IO.File.Exists(configPath))
            {
                try { configBackup = System.IO.File.ReadAllText(configPath); }
                catch { }
            }
            try
            {
                System.IO.Directory.Delete(theTargetDir, true);
            }
            catch
            {
                return;
            }
            System.IO.Directory.CreateDirectory(theTargetDir);
            if (configBackup != null)
            {
                try { System.IO.File.WriteAllText(configPath, configBackup); }
                catch { }
            }
        }

        private static string ReadModId(JObject theManifest)
        {
            if (theManifest == null) return null;
            JToken id = theManifest["id"];
            return id == null ? null : id.ToString().Trim();
        }

        private static void ExtractAssetDirectory(AssetManager theAssets, string theAssetDir, string theTargetDir, System.IO.TextWriter log)
        {
            System.IO.Directory.CreateDirectory(theTargetDir);
            string[] children = theAssets.List(theAssetDir);
            if (children == null) return;
            foreach (string child in children)
            {
                string assetPath = theAssetDir + "/" + child;
                string destPath = System.IO.Path.Combine(theTargetDir, child);
                string[] sub = theAssets.List(assetPath);
                if (sub != null && sub.Length > 0)
                {
                    ExtractAssetDirectory(theAssets, assetPath, destPath, log);
                }
                else
                {
                    // 升级时保留玩家在该 MOD 内的独立配置
                    if (string.Equals(child, "mod_config.ini", StringComparison.OrdinalIgnoreCase)
                        && System.IO.File.Exists(destPath)) continue;
                    using (System.IO.Stream src = theAssets.Open(assetPath))
                    using (System.IO.FileStream dst = System.IO.File.Create(destPath))
                    {
                        src.CopyTo(dst);
                    }
                }
            }
        }

        /// <summary>把 MOD 加载日志镜像到 logcat（tag: PVZ-MOD），便于 adb 验证。</summary>
        private sealed class LogcatTextWriter : System.IO.TextWriter
        {
            public override System.Text.Encoding Encoding
            {
                get
                {
                    return System.Text.Encoding.UTF8;
                }
            }

            public override void Write(string value)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    Android.Util.Log.Info("PVZ-MOD", value);
                }
            }

            public override void WriteLine(string value)
            {
                Android.Util.Log.Info("PVZ-MOD", value ?? string.Empty);
            }
        }
    }
}
