using System;
using System.IO;
using Lawn.Modding;

namespace EliteWaves
{
	internal static class EliteWavesLog
	{
		private static string sLogPath;

		public static void Configure(string thePath)
		{
			sLogPath = thePath;
		}

		public static void Info(string theLine)
		{
			Console.WriteLine("[elite_waves] " + theLine);
			Write(theLine);
		}

		public static void Warn(string theLine)
		{
			Console.WriteLine("[elite_waves][WARN] " + theLine);
			Write("WARN " + theLine);
		}

		public static void Error(string theLine)
		{
			Console.WriteLine("[elite_waves][ERROR] " + theLine);
			Write("ERROR " + theLine);
		}

		private static void Write(string theLine)
		{
			try
			{
				if (string.IsNullOrEmpty(sLogPath))
				{
					string root = ModLoader.ModsDirectory;
					if (string.IsNullOrEmpty(root)) root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
					sLogPath = Path.Combine(root, "elite_waves", "elite_waves_log.txt");
				}
				Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
				File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theLine + "\r\n");
			}
			catch
			{
			}
		}
	}
}
