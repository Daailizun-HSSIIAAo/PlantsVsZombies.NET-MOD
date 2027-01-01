// ============================================================================
// MOD 热重启（管理器“应用后热重启生效”）
//
// 与单 MOD 热重载（ModHotReloader 文件监听/手动换代）的区别：
//   * 热重启面向“刚在管理器里应用的一批磁盘变更”（导入/更新/卸载/启停/排序/切换档案）；
//   * 一次性卸载全部非 shared MOD（下游先卸），再按磁盘当前 enabled/order 交给 ModLoader.LoadMods
//     重新加载，使新增、移除、顺序变化整体生效，无需退出并重启游戏进程；
//   * shared 契约程序集加载在默认 ALC、无法替换：未变更时保留已加载实例（跳过重复加载）；
//     一旦共享契约 MOD 被停用/卸载/改版本或改内容哈希，则整体拒绝热重启并提示完整重启。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Lawn.Modding
{
	/// <summary>MOD 热重启结果。</summary>
	public sealed class ModHotRestartReport
	{
		/// <summary>热重启流程是否实际执行（共享契约变更被拦截时为 false）。</summary>
		public bool Performed;
		/// <summary>存在必须完整重启的共享契约变更，热重启被拒绝。</summary>
		public bool RequiresFullRestart;
		public int UnloadedCount;
		public int LoadedCount;
		public int ActiveCount;
		public int KeptSharedCount;
		public int FailedCount;
		public readonly List<string> Blockers = new List<string>();
		public readonly List<string> Errors = new List<string>();
		public readonly List<string> Messages = new List<string>();
		public string Text { get; set; }

		public bool Ok
		{
			get { return this.Performed && !this.RequiresFullRestart && this.FailedCount == 0 && this.Errors.Count == 0; }
		}

		public string BuildText()
		{
			StringBuilder sb = new StringBuilder();
			if (!this.Performed)
			{
				sb.Append(this.RequiresFullRestart ? "热重启未执行：以下共享契约变更需完整重启游戏后生效" : "热重启未执行");
			}
			else
			{
				sb.Append("热重启完成：卸载 ").Append(this.UnloadedCount).Append(" 个，重新加载 ").Append(this.LoadedCount)
					.Append(" 个，当前生效 ").Append(this.ActiveCount).Append(" 个");
				if (this.KeptSharedCount > 0) sb.Append("（保留共享契约 ").Append(this.KeptSharedCount).Append(" 个）");
				sb.Append("，失败 ").Append(this.FailedCount).Append(" 个");
			}
			foreach (string blocker in this.Blockers) sb.Append("\n[需完整重启] ").Append(blocker);
			foreach (string message in this.Messages) sb.Append("\n[提示] ").Append(message);
			foreach (string error in this.Errors) sb.Append("\n[失败] ").Append(error);
			this.Text = sb.ToString();
			return this.Text;
		}
	}

	public static partial class ModHotReloader
	{
		private static long sSuppressWatcherUntilTicks;

		/// <summary>把 LoadMods 的逐行日志同时转写进 mods_log.txt 与调用方输出。</summary>
		private sealed class HotRestartLogWriter : TextWriter
		{
			private readonly TextWriter mOut;
			private readonly StringBuilder mLine = new StringBuilder();

			public HotRestartLogWriter(TextWriter theOut) { this.mOut = theOut; }
			public override Encoding Encoding { get { return Encoding.UTF8; } }
			public override void Write(char value)
			{
				if (value == '\n') { this.FlushLine(); return; }
				if (value == '\r') return;
				this.mLine.Append(value);
			}
			public override void Write(string value)
			{
				if (string.IsNullOrEmpty(value)) return;
				for (int i = 0; i < value.Length; i++) this.Write(value[i]);
			}
			private void FlushLine()
			{
				string line = this.mLine.ToString();
				this.mLine.Length = 0;
				AppendLog(line);
				try { if (this.mOut != null) this.mOut.WriteLine(line); } catch { }
			}
			public override void Flush() { try { if (this.mOut != null) this.mOut.Flush(); } catch { } }
		}

		/// <summary>
		/// 判定一个已加载的共享契约 MOD 能否跨热重启保留：返回 null 表示未变更可保留；
		/// 否则返回“需完整重启”的原因（shared 程序集常驻默认 ALC，运行中不可替换）。
		/// </summary>
		public static string CheckSharedHotRestartBlocker(ModInfo theLoaded, ModInfo theDisk)
		{
			if (theLoaded == null || theDisk == null) return null;
			string id = string.IsNullOrEmpty(theLoaded.Id) ? "?" : theLoaded.Id;
			if (!theDisk.Enabled) return "共享契约 MOD " + id + " 已停用（需完整重启）";
			if (!theDisk.Shared) return "共享契约 MOD " + id + " 不再声明 shared（需完整重启）";
			if (!string.Equals(theLoaded.Id ?? string.Empty, theDisk.Id ?? string.Empty, StringComparison.OrdinalIgnoreCase))
				return "共享契约 MOD " + id + " 的 id 已变更为 " + (theDisk.Id ?? string.Empty) + "（需完整重启）";
			if (!string.Equals(theLoaded.Version ?? string.Empty, theDisk.Version ?? string.Empty, StringComparison.OrdinalIgnoreCase))
				return "共享契约 MOD " + id + " 版本已变化（" + (theLoaded.Version ?? "?") + " → " + (theDisk.Version ?? "?") + "，需完整重启）";
			if (!string.IsNullOrEmpty(theLoaded.ContentHash) || !string.IsNullOrEmpty(theDisk.ContentHash))
			{
				if (!string.Equals(theLoaded.ContentHash ?? string.Empty, theDisk.ContentHash ?? string.Empty, StringComparison.OrdinalIgnoreCase))
					return "共享契约 MOD " + id + " 内容哈希已变化（需完整重启）";
			}
			return null;
		}

		private static void ClearPendingChanges()
		{
			lock (sLock) { sPendingChanges.Clear(); }
		}

		/// <summary>
		/// MOD 热重启：卸载全部非 shared MOD（下游先卸），再按磁盘当前 enabled/order 重新加载当前 MOD 集合。
		/// 必须在游戏主线程调用（文件监听回调与手动热重载也使用同一把重载锁）。
		/// </summary>
		public static ModHotRestartReport HotRestart(string theBaseDirectory = null, TextWriter theOutput = null)
		{
			ModHotRestartReport report = new ModHotRestartReport();
			lock (sReloadLock)
			{
				string baseDir = theBaseDirectory;
				if (string.IsNullOrEmpty(baseDir)) { lock (sLock) baseDir = sBaseDirectory; }
				if (string.IsNullOrEmpty(baseDir)) baseDir = AppDomain.CurrentDomain.BaseDirectory;
				HotRestartLogWriter log = new HotRestartLogWriter(theOutput);
				log.Write("[ModHotRestart] === 开始 MOD 热重启 (" + baseDir + ") ===\n");
				try
				{
					List<ModLoader.LoadedModState> states = ModLoader.SnapshotLoadedStates();
					List<ModLoader.LoadedModState> nonShared = new List<ModLoader.LoadedModState>();
					List<ModLoader.LoadedModState> shared = new List<ModLoader.LoadedModState>();
					foreach (ModLoader.LoadedModState state in states)
					{
						if (state == null || state.Info == null) continue;
						if (state.Info.Shared) shared.Add(state);
						else nonShared.Add(state);
					}
					// 1) 共享契约预检：任何会改变共享契约集合/内容的变更都无法在运行中替换，整体拒绝，不留下半重启状态。
					foreach (ModLoader.LoadedModState state in shared)
					{
						string dir = state.Directory;
						if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
						{
							report.Blockers.Add("共享契约 MOD " + state.Info.Id + " 目录已删除或移走（需完整重启）");
							continue;
						}
						ModInfo disk;
						try
						{
							disk = ModLoader.ParseManifestForReload(dir);
							if (string.IsNullOrEmpty(disk.Id)) disk.Id = Path.GetFileName(dir);
						}
						catch (Exception ex)
						{
							report.Blockers.Add("共享契约 MOD " + state.Info.Id + " 清单解析失败（" + ex.Message + "，需完整重启）");
							continue;
						}
						string blocker = CheckSharedHotRestartBlocker(state.Info, disk);
						if (blocker != null) report.Blockers.Add(blocker);
					}
					if (report.Blockers.Count > 0)
					{
						report.Performed = false;
						report.RequiresFullRestart = true;
						report.Messages.Add("共享契约 MOD 常驻默认上下文，无法在运行中替换；已应用的磁盘变更将在下次启动生效。");
						log.Write("[ModHotRestart] 已拒绝热重启：存在需完整重启的共享契约变更\n");
						report.BuildText();
						return report;
					}
					// 2) 清空文件监听待处理队列，防止管理器写盘触发的事件与本次热重启重复/交错。
					ClearPendingChanges();
					// 3) 按“依赖方先卸载”的顺序卸载全部非 shared MOD。
					List<ModLoader.LoadedModState> remaining = new List<ModLoader.LoadedModState>(nonShared);
					while (remaining.Count > 0)
					{
						int pick = 0;
						for (int i = 0; i < remaining.Count; i++)
						{
							string id = remaining[i].Info.Id;
							bool hasLoadedDependent = false;
							foreach (string dependentId in ModLoader.GetHardDependents(id, false))
							{
								for (int j = 0; j < remaining.Count; j++)
								{
									if (j != i && remaining[j].Info != null && string.Equals(remaining[j].Info.Id, dependentId, StringComparison.OrdinalIgnoreCase))
									{
										hasLoadedDependent = true;
										break;
									}
								}
								if (hasLoadedDependent) break;
							}
							if (!hasLoadedDependent) { pick = i; break; }
						}
						ModLoader.LoadedModState state = remaining[pick];
						remaining.RemoveAt(pick);
						try
						{
							log.Write("[ModHotRestart] 卸载 " + state.Info.Id + " v" + state.Info.Version + "\n");
							ModLoader.UnloadState(state, "MOD 管理器热重启", delegate(string line) { log.Write(line + "\n"); }, true);
							report.UnloadedCount++;
						}
						catch (Exception ex)
						{
							report.Errors.Add("卸载 " + state.Info.Id + " 失败: " + ex.Message);
						}
					}
					// 4) 让旧 ALC 有回收机会（一次性动作，不影响每帧性能）。
					try { GC.Collect(); GC.WaitForPendingFinalizers(); } catch { }
					// 5) 按磁盘 enabled/order 重新加载；未变更的 shared 契约保留已加载实例，跳过重复加载。
					ModLoadResult result = ModLoader.LoadMods(baseDir, log, true);
					report.LoadedCount = result.LoadedCount;
					report.FailedCount = result.FailedCount;
					report.ActiveCount = ModLoader.LoadedMods.Count;
					report.KeptSharedCount = shared.Count;
					foreach (string err in result.Errors) report.Errors.Add(err);
					report.Performed = true;
					report.RequiresFullRestart = false;
					log.Write("[ModHotRestart] 热重启完成：卸载 " + report.UnloadedCount + " 个，重新加载 " + report.LoadedCount + " 个，当前生效 " + report.ActiveCount + " 个，失败 " + report.FailedCount + " 个\n");
					sLastMessage = "热重启完成：卸载 " + report.UnloadedCount + " / 加载 " + report.LoadedCount + " / 生效 " + report.ActiveCount + " / 失败 " + report.FailedCount;
				}
				catch (Exception ex)
				{
					report.Errors.Add("热重启异常: " + ex.Message);
					log.Write("[ModHotRestart][错误] 热重启异常: " + ex + "\n");
				}
				finally
				{
					// 6) 忽略本次写盘在监听器里残留的延迟事件，避免后续帧重复热重载。
					ClearPendingChanges();
					Interlocked.Exchange(ref sSuppressWatcherUntilTicks, DateTime.UtcNow.AddMilliseconds(800).Ticks);
				}
				report.BuildText();
				return report;
			}
		}
	}
}
