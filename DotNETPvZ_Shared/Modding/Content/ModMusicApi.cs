// 通过 SoundEffect 播放简短、可循环的 MOD 音乐。此通道有意不触碰原版的
// MusicTune / MediaPlayer 通道；MOD 音乐可以与关卡音乐同时混合播放。
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework.Audio;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>以文件为音源、支持循环的短音乐片段，可独立调节音量并支持淡入淡出。</summary>
	public static class ModMusicApi
	{
		private const int SuggestedMusicBudget = 8;

		private sealed class Track
		{
			public string OwnerId = string.Empty;
			public string Id = string.Empty;
			public string NamespacedId = string.Empty;
			public string Path = string.Empty;
			public bool IsActive = true;
			public bool Removed;
			public SoundEffect Effect;
		}

		private sealed class Playback
		{
			public Track Track;
			public SoundEffectInstance Instance;
			public float FadeInTotal;
			public float FadeInElapsed;
			public float FadeOutTotal;
			public float FadeOutElapsed;
			public bool FadingOut;
			public bool Paused;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Track> sTracks = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
		private static Playback sCurrent;
		private static float sVolume = 1f;

		private static string Owner { get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; } }

		private static void Log(string msg)
		{
			ModDiagnostics.Log("Music", msg);
		}

		private static string ModsRoot
		{
			get
			{
				if (!string.IsNullOrEmpty(ModLoader.ModsDirectory)) return ModLoader.ModsDirectory;
				return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			}
		}

		private static string Key(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return string.Empty;
			theId = theId.Trim();
			return theId.IndexOf(':') >= 0 ? theId : Owner + ":" + theId;
		}

		private static bool NormalizeId(string theId, out string owner, out string local)
		{
			owner = Owner;
			local = (theId ?? string.Empty).Trim();
			if (local.Length == 0) return false;
			int colon = local.IndexOf(':');
			if (colon == local.Length - 1) return false;
			if (colon > 0)
			{
				string prefix = local.Substring(0, colon);
				// 音乐注册/播放只允许调用者自己的 owner，禁止用 ../ 或他人命名空间逃出 Mods/<owner>/art/music。
				if (!string.Equals(prefix, Owner, StringComparison.OrdinalIgnoreCase)) return false;
				owner = Owner; local = local.Substring(colon + 1);
			}
			else if (colon == 0) return false;
			if (local.Length == 0 || local == "." || local == ".." || local.IndexOf('/') >= 0 || local.IndexOf('\\') >= 0 || local.IndexOf('\0') >= 0 || local.IndexOf(':') >= 0) return false;
			if (string.IsNullOrEmpty(owner) || owner == "." || owner == ".." || owner.IndexOf('/') >= 0 || owner.IndexOf('\\') >= 0 || owner.IndexOf('\0') >= 0 || owner.IndexOf(':') >= 0) return false;
			return true;
		}

		private static bool NormalizePath(string thePath, out string normalized)
		{
			normalized = string.Empty;
			string path = (thePath ?? string.Empty).Trim();
			if (path.Length == 0 || System.IO.Path.IsPathRooted(path) || path.IndexOf('\0') >= 0) return false;
			normalized = path.Replace('\\', '/');
			string[] parts = normalized.Split('/');
			for (int i = 0; i < parts.Length; i++)
				if (parts[i] == ".." || parts[i] == "." || parts[i].Length == 0) return false;
			if (normalized.StartsWith("/", StringComparison.Ordinal)) return false;
			string ext = System.IO.Path.GetExtension(normalized).ToLowerInvariant();
			return ext == ".wav" || ext == ".mp3" || ext == ".wma";
		}

		private static void StopCurrentLocked()
		{
			Playback p = sCurrent;
			sCurrent = null;
			if (p == null) return;
			if (p.Instance != null)
			{
				try { p.Instance.Stop(); } catch { }
				try { p.Instance.Dispose(); } catch { }
			}
			p.Instance = null;
		}

		private static void UnloadTrackLocked(Track t)
		{
			if (t == null) return;
			t.Removed = true;
			t.IsActive = false;
			if (sCurrent != null && ReferenceEquals(sCurrent.Track, t)) StopCurrentLocked();
			if (t.Effect != null)
			{
				try { t.Effect.Dispose(); } catch { }
				t.Effect = null;
			}
		}

		private static bool MusicSwitchEnabled()
		{
			try { return GlobalStaticVars.gSexyAppBase == null || GlobalStaticVars.gSexyAppBase.mMusicEnabled; }
			catch { return true; }
		}

		private static float EffectiveVolume(float fadeFactor)
		{
			if (!MusicSwitchEnabled()) return 0f;
			float v = sVolume * fadeFactor;
			return float.IsNaN(v) || float.IsInfinity(v) ? 0f : Math.Max(0f, Math.Min(1f, v));
		}

		private static void ApplyVolumeLocked(Playback p)
		{
			if (p == null || p.Instance == null) return;
			float fade = 1f;
			if (p.FadeInTotal > 0f && p.FadeInElapsed < p.FadeInTotal)
				fade = Math.Max(0f, Math.Min(1f, p.FadeInElapsed / p.FadeInTotal));
			if (p.FadingOut && p.FadeOutTotal > 0f)
				fade = Math.Max(0f, Math.Min(fade, 1f - p.FadeOutElapsed / p.FadeOutTotal));
			try { p.Instance.Volume = EffectiveVolume(fade); } catch { }
		}

		/// <summary>相对 Mods/&lt;owner&gt;/art/music/ 加载一个可循环播放的音乐片段。音乐 Id 非法、路径越界、文件不存在、无法解码或发生异常时返回 false（并记录日志）；同 Id 重新加载会替换旧片段并停止其正在播放的实例。</summary>
		public static bool LoadMusic(string musicId, string path)
		{
			lock (sLock)
			{
				string owner, local, normalized;
				if (!NormalizeId(musicId, out owner, out local)) { Log("invalid music id: " + musicId); return false; }
				if (!NormalizePath(path, out normalized)) { Log("invalid music path: " + path); return false; }
				string key = owner + ":" + local;
				try
				{
					string root = System.IO.Path.GetFullPath(System.IO.Path.Combine(ModsRoot, owner, "art", "music"));
					string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, normalized.Replace('/', System.IO.Path.DirectorySeparatorChar)));
					if (!full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
					{
						Log("path escapes music root: " + key);
						return false;
					}
					if (!File.Exists(full)) { Log("music file not found: " + full); return false; }
					SoundEffect effect;
					using (FileStream fs = File.OpenRead(full))
					{
						effect = SoundEffect.FromStream(fs);
					}
					if (effect == null) { Log("failed to decode " + key); return false; }
					Track old;
					if (sTracks.TryGetValue(key, out old)) UnloadTrackLocked(old);
					sTracks[key] = new Track { OwnerId = owner, Id = local, NamespacedId = key, Path = normalized, Effect = effect };
					int count = 0;
					foreach (Track t in sTracks.Values)
						if (string.Equals(t.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) count++;
					if (count > SuggestedMusicBudget) Log("owner " + owner + " has " + count + " music phrases (suggested budget " + SuggestedMusicBudget + ")");
					return true;
				}
				catch (Exception ex)
				{
					Log("failed to load " + key + ": " + ex.Message);
					return false;
				}
			}
		}

		/// <summary>开始播放已加载的音乐片段，会先停止当前正在播放的片段（即使新片段随后启动失败）。fadeInSeconds 为可选的淡入秒数，非正数、NaN 或无穷大按 0（不淡入）处理；片段未加载时记录日志并保持静音。</summary>
		public static void PlayMusic(string musicId, bool loop = true, float fadeInSeconds = 0f)
		{
			lock (sLock)
			{
				string key = Key(musicId);
				Track t;
				if (key.Length == 0 || !sTracks.TryGetValue(key, out t) || t.Removed || t.Effect == null)
				{
					Log("music not loaded: " + musicId);
					return;
				}
				StopCurrentLocked();
				SoundEffectInstance instance = null;
				try
				{
					instance = t.Effect.CreateInstance();
					if (instance == null) return;
					instance.IsLooped = loop;
					instance.Pan = 0f;
					float fade = float.IsNaN(fadeInSeconds) || float.IsInfinity(fadeInSeconds) ? 0f : Math.Max(0f, fadeInSeconds);
					Playback p = new Playback { Track = t, Instance = instance, FadeInTotal = fade };
					ApplyVolumeLocked(p);
					instance.Play();
					sCurrent = p;
				}
				catch (Exception ex)
				{
					try { if (instance != null) instance.Dispose(); } catch { }
					Log("play failed for " + key + ": " + ex.Message);
				}
			}
		}

		/// <summary>停止 MOD 音乐。fadeOutSeconds 为正的有限数时平滑淡出；为零、负数、NaN 或无穷大时立即停止。已在淡出中且新时长不更短时，保持原淡出进度。</summary>
		public static void StopMusic(float fadeOutSeconds = 0f)
		{
			lock (sLock)
			{
				if (sCurrent == null) return;
				if (float.IsNaN(fadeOutSeconds) || float.IsInfinity(fadeOutSeconds) || fadeOutSeconds <= 0f)
				{
					StopCurrentLocked();
					return;
				}
				if (!sCurrent.FadingOut || fadeOutSeconds < sCurrent.FadeOutTotal)
				{
					sCurrent.FadingOut = true;
					sCurrent.FadeOutTotal = fadeOutSeconds;
					sCurrent.FadeOutElapsed = 0f;
				}
			}
		}

		public static void PauseMusic()
		{
			lock (sLock)
			{
				if (sCurrent == null || sCurrent.Instance == null || sCurrent.Paused) return;
				try
				{
					if (sCurrent.Instance.State == SoundState.Playing)
					{
						sCurrent.Instance.Pause();
						sCurrent.Paused = true;
					}
				}
				catch { }
			}
		}

		public static void ResumeMusic()
		{
			lock (sLock)
			{
				if (sCurrent == null || sCurrent.Instance == null || !sCurrent.Paused) return;
				try
				{
					if (sCurrent.Instance.State == SoundState.Paused)
					{
						sCurrent.Instance.Resume();
						sCurrent.Paused = false;
					}
				}
				catch { }
			}
		}

		/// <summary>设置独立的 MOD 音乐音量（0..1，越界夹取）。NaN 或无穷大时忽略本次调用；游戏全局音乐开关仍然生效（关闭时有效输出音量为 0）。</summary>
		public static void SetMusicVolume(float volume)
		{
			if (float.IsNaN(volume) || float.IsInfinity(volume)) return;
			lock (sLock)
			{
				sVolume = Math.Max(0f, Math.Min(1f, volume));
				ApplyVolumeLocked(sCurrent);
			}
		}

		public static void UnloadMusic(string musicId)
		{
			lock (sLock)
			{
				string key = Key(musicId);
				Track t;
				if (key.Length == 0 || !sTracks.TryGetValue(key, out t)) return;
				sTracks.Remove(key);
				UnloadTrackLocked(t);
			}
		}

		/// <summary>当给定片段正是当前活跃的 MOD 音乐且处于 Playing 状态（含淡入/淡出阶段）时返回 true；暂停、停止、已播完或已被替换时返回 false。</summary>
		public static bool IsMusicPlaying(string musicId)
		{
			lock (sLock)
			{
				string key = Key(musicId);
			if (key.Length == 0 || sCurrent == null || !string.Equals(sCurrent.Track.NamespacedId, key, StringComparison.OrdinalIgnoreCase)) return false;
				try { return sCurrent.Instance != null && sCurrent.Instance.State == SoundState.Playing && !sCurrent.Paused; }
				catch { return false; }
			}
		}

		/// <summary>停止并卸载指定 OwnerId 拥有的全部已加载音乐片段（包括正在播放的其一片段），用于热重载/卸载。ownerId 为空时不做任何事；匹配 Owner 不区分大小写。</summary>
		public static void UnloadAllByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Track> kv in sTracks)
					if (string.Equals(kv.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Track t = sTracks[keys[i]];
					sTracks.Remove(keys[i]);
					UnloadTrackLocked(t);
				}
			}
		}

		internal static void Tick(float theDeltaSeconds)
		{
			float dt = float.IsNaN(theDeltaSeconds) || float.IsInfinity(theDeltaSeconds) ? 0f : Math.Max(0f, theDeltaSeconds);
			lock (sLock)
			{
				Playback p = sCurrent;
				if (p == null) return;
				if (p.Instance == null) { StopCurrentLocked(); return; }
				SoundState state;
				try { state = p.Instance.State; } catch { StopCurrentLocked(); return; }
				if (state == SoundState.Stopped)
				{
					// 非循环片段已自然播放结束（或操作系统音频设备将其停止）。
					StopCurrentLocked();
					return;
				}
				if (p.Paused) return;
				if (p.FadeInElapsed < p.FadeInTotal) p.FadeInElapsed = Math.Min(p.FadeInTotal, p.FadeInElapsed + dt);
				if (p.FadingOut)
				{
					p.FadeOutElapsed += dt;
					if (p.FadeOutElapsed >= p.FadeOutTotal) { StopCurrentLocked(); return; }
				}
				ApplyVolumeLocked(p);
			}
		}
	}
}
