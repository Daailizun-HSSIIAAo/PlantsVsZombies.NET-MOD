// Short, looping MOD music via SoundEffect. This deliberately does not touch the vanilla
// MusicTune / MediaPlayer channels; MOD music can mix alongside a level's music.
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework.Audio;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>File-backed short music phrases with independent volume, looping and fades.</summary>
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

		/// <summary>Loads a loopable phrase relative to Mods/&lt;owner&gt;/art/music/. Returns false on invalid or undecodable input.</summary>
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

		/// <summary>Starts a loaded phrase, replacing any phrase currently playing. fadeInSeconds is optional.</summary>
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

		/// <summary>Stops MOD music. A positive fadeOutSeconds fades smoothly; zero stops immediately.</summary>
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

		/// <summary>Sets the independent MOD music volume (0..1). The game's global music switch is still respected.</summary>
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

		/// <summary>True when the given phrase is the active (Playing, including fading) MOD music.</summary>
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

		/// <summary>Stops and unloads all phrases owned by a MOD (used during hot reload/unload).</summary>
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
					// A non-looping phrase ended (or the OS audio device stopped it).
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
