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

		internal static void BeginLoad()
		{
			lock (sGate) { sSeen.Clear(); sCounts.Clear(); sPending.Clear(); sLoading = true; }
		}

		internal static void EndLoad()
		{
			lock (sGate) { sLoading = false; }
		}

		internal static void TakePending(StringBuilder theSink)
		{
			lock (sGate)
			{
				for (int i = 0; i < sPending.Count; i++) theSink.Append(sPending[i]).Append("\r\n");
				sPending.Clear();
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
			get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ModLoader.LogFileName); }
		}
	}
}
