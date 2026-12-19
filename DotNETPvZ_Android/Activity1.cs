using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Microsoft.Xna.Framework;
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

            // MOD 系统：从应用外部文件目录加载外置 MOD（不可用时回落内部目录）。
            // 推送方式见 tools\deploy_mods_android.ps1；日志镜像到 logcat（tag PVZ-MOD）。
            string modsBase = GetModsBaseDirectory();
            try
            {
                // 首启即创建 MOD 根目录（应用属主），便于外部推送
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(modsBase, Lawn.Modding.ModLoader.ModsFolderName));
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(modsBase, "ResourcePacks"));
            }
            catch
            {
            }
            // 预补丁 IL 的 MOD 程序集引用在 LoadMods JIT 编译期解析：钩子必须先于 LoadMods 安装
            // 并告知 MOD 目录，使钩子能独立按名加载
            Lawn.Modding.ModLoader.ConfigureAndroidModLoading(
                System.IO.Path.Combine(modsBase, Lawn.Modding.ModLoader.ModsFolderName));
            Lawn.Modding.ModLoader.LoadMods(modsBase, new LogcatTextWriter());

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
