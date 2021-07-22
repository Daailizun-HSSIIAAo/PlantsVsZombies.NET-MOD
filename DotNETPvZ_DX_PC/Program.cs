using System;
using Sexy;
using System.IO.Compression;
using System.Windows.Forms;

namespace DotNETPvZ
{
    public static class Program
    {
        [STAThread]
        static void Main()
        {
            const string PackFileName = "Assets.zip";
#if !DEBUG
            try
            {
#endif

                var game = new Main();
#if !DEBUG
                //MessageBox.Show(AppDomain.CurrentDomain.BaseDirectory, "Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ZipFile.ExtractToDirectory(PackFileName, AppDomain.CurrentDomain.BaseDirectory, true);
#endif
            game.Window.Title = String.Format
            ("植物大战僵尸.Net v{0}", Lawn.LawnApp.AppVersionNumber);
            game.Run();
#if !DEBUG
            }
            catch (NullReferenceException err)
            {
                MessageBox.Show(err.ToString(), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (System.IO.FileNotFoundException)
            {
                MessageBox.Show(String.Format("请将 {0} 放置于执行目录下", PackFileName), "未找到资源包", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Microsoft.Xna.Framework.Content.ContentLoadException err)
            {
                MessageBox.Show("错误：未找到内部资源\n" + ((err.InnerException == null) ? err.Message : err.InnerException.Message), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception err)
            {
                MessageBox.Show(err.ToString(), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
#endif
        }
    }
}
