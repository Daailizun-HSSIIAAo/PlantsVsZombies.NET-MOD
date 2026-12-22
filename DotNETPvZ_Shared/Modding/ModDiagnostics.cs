// Bounded, release-visible diagnostics for the new MOD resource facades. Messages are
// de-duplicated (first failure only), limited per category, and written to mods_log.txt.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModDiagnostics
	{
		private const int MaxPerCategory = 96;
		private static readonly object sGate = new object();
		private static readonly HashSet<string> sSeen = new HashSet<string>(StringComparer.Ordinal);
		private static readonly Dictionary<string, int> sCounts = new Dictionary<string, int>(StringComparer.Ordinal);
		private static readonly List<string> sPending = new List<string>();
		private static bool sLoading;
		internal static string LogDirectoryOverride;

		internal static void BeginLoad()
		{
			lock (sGate) { sSeen.Clear(); sCounts.Clear(); sPending.Clear(); sLoading = true; }
		}

		internal static void EndLoad()
		{
			// 与 Log 的入队/直接落盘判定使用同一把锁：先标记加载结束再原子排空剩余队列，消除 WriteLog 与 EndLoad 之间的丢失窗口。
			lock (sGate)
			{
				sLoading = false;
				for (int i = 0; i < sPending.Count; i++) { try { File.AppendAllText(LogPath, sPending[i] + "\r\n"); } catch { } }
				sPending.Clear();
			}
		}

		internal static void TakePending(StringBuilder theSink)
		{
			lock (sGate)
			{
				for (int i = 0; i < sPending.Count; i++) theSink.Append(sPending[i]).Append("\r\n");
				sPending.Clear();
			}
		}
		/// <summary>与 Log 共用写锁：一次持锁完成 pending 排空和整文件重写，后台诊断不会落在 TakePending 与 WriteAllText 之间再被覆盖。</summary>
		internal static void WriteLoadLog(string thePath, string theHeader)
		{
			lock (sGate)
			{
				StringBuilder sb = new StringBuilder(theHeader ?? string.Empty);
				for (int i = 0; i < sPending.Count; i++) sb.Append(sPending[i]).Append("\r\n");
				sPending.Clear();
				File.WriteAllText(thePath, sb.ToString());
			}
		}

		internal static void Log(string theCategory, string theMessage)
		{
			try
			{
				string category = string.IsNullOrEmpty(theCategory) ? "Mod" : theCategory;
				string body = theMessage ?? string.Empty;
				string key = category + "\n" + body;
				string line = "[" + category + "] " + body;
				try { System.Diagnostics.Debug.WriteLine(line); } catch { }
				lock (sGate)
				{
					if (sSeen.Contains(key)) return;
					int count;
					sCounts.TryGetValue(category, out count);
					if (count >= MaxPerCategory)
					{
						if (sSeen.Add(category + "\n<limit>"))
						{
							line = "[" + category + "] further diagnostics suppressed (limit " + MaxPerCategory + ")";
							if (sLoading) sPending.Add(line);
							else File.AppendAllText(LogPath, line + "\r\n");
						}
						return;
					}
					sSeen.Add(key);
					sCounts[category] = count + 1;
					if (sLoading) { sPending.Add(line); return; }
					File.AppendAllText(LogPath, line + "\r\n");
				}
			}
			catch { }
		}

		private static string LogPath
		{
			get { return Path.Combine(!string.IsNullOrEmpty(LogDirectoryOverride) ? LogDirectoryOverride : AppDomain.CurrentDomain.BaseDirectory, ModLoader.LogFileName); }
		}
	}
}
