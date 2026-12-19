// File-backed MOD sound registry and the public audio facade.
// MOD sounds use SoundEffect.FromStream and a small voice pool, completely separate
// from the vanilla Foley table. Decoding is lazy, so registration has no cost for
// sounds that are never played.
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework.Audio;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>Definition of an owner-scoped sound below Mods/&lt;owner&gt;/art/sounds/.</summary>
	public sealed class ModSoundDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		/// <summary>Relative to Mods/&lt;owner&gt;/art/sounds/ (.wav, .mp3 or .wma).</summary>
		public string Path = string.Empty;
		/// <summary>Base volume in the 0..1 range, multiplied with the per-play volume.</summary>
		public float DefaultVolume = 1f;
	}

	/// <summary>Runtime sound registry. Lazily decodes and pools voices; missing or broken files never throw to MOD code on Play.</summary>
	public static class ModSoundRegistry
	{
		private const int MaxVoices = 32;
		private const int MaxVoicesPerSound = 8;
		private const int SuggestedSoundBudget = 128;

		private sealed class Entry
		{
			public ModSoundDefinition Def;
			public SoundEffect Effect;
			public bool Attempted;
			public bool Failed;
			public bool Removed;
			public int RefCount;
			public readonly List<Voice> Voices = new List<Voice>();
		}

		private sealed class Voice
		{
			public Entry Entry;
			public SoundEffectInstance Instance;
			public long Sequence;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<Voice> sVoices = new List<Voice>();
		private static long sNextSequence;

		private static string Owner { get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; } }

		private static string Key(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return string.Empty;
			theId = theId.Trim();
			return theId.IndexOf(':') >= 0 ? theId : Owner + ":" + theId;
		}

		private static void Log(string msg)
		{
			ModDiagnostics.Log("Sound", msg);
		}

		private static void ValidateRelativePath(string thePath, out string normalized)
		{
			string path = (thePath ?? string.Empty).Trim();
			if (path.Length == 0 || System.IO.Path.IsPathRooted(path) || path.IndexOf('\0') >= 0)
				throw new ArgumentException("Sound Path must be relative to art/sounds/", "theDef");
			normalized = path.Replace('\\', '/');
			string[] parts = normalized.Split('/');
			for (int i = 0; i < parts.Length; i++)
				if (parts[i] == ".." || parts[i] == "." || parts[i].Length == 0)
					throw new ArgumentException("Sound Path must not contain empty, '.' or '..' segments", "theDef");
			if (normalized.StartsWith("/", StringComparison.Ordinal))
				throw new ArgumentException("Sound Path must be relative", "theDef");
			string ext = System.IO.Path.GetExtension(normalized).ToLowerInvariant();
			if (ext != ".wav" && ext != ".mp3" && ext != ".wma")
				throw new ArgumentException("Sound format must be .wav, .mp3 or .wma", "theDef");
		}

		private static string ModsRoot
		{
			get
			{
				if (!string.IsNullOrEmpty(ModLoader.ModsDirectory)) return ModLoader.ModsDirectory;
				return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			}
		}

		/// <summary>纯校验：复用注册规则检查定义，但不修改注册表/定义对象。无效时抛 ArgumentException。</summary>
		public static void ValidateSoundDefinition(ModSoundDefinition theDef)
		{
			string owner, local, normalized;
			ValidateSoundDefinitionCore(theDef, out owner, out local, out normalized);
		}

		private static void ValidateSoundDefinitionCore(ModSoundDefinition theDef, out string owner, out string local, out string normalized)
		{
			if (theDef == null) throw new ArgumentNullException("theDef");
			local = (theDef.Id ?? string.Empty).Trim();
			if (local.Length == 0) throw new ArgumentException("Sound Id is required", "theDef");
			int colon = local.IndexOf(':');
			if (colon == local.Length - 1) throw new ArgumentException("Sound Id has no local name", "theDef");
			owner = Owner;
			if (colon > 0)
			{
				owner = local.Substring(0, colon);
				local = local.Substring(colon + 1);
			}
			else if (colon == 0) throw new ArgumentException("Sound Id cannot start with ':'", "theDef");
			ValidateRelativePath(theDef.Path, out normalized);
			if (!System.IO.File.Exists(ModResourceGuard.ResolveInside(owner, "sounds", normalized)))
				throw new ArgumentException("Sound file not found: " + normalized, "theDef");
			if (float.IsNaN(theDef.DefaultVolume) || float.IsInfinity(theDef.DefaultVolume))
				throw new ArgumentOutOfRangeException("theDef", "DefaultVolume must be a finite number");
		}

		/// <summary>Registers a sound definition. Invalid definitions throw ArgumentException.</summary>
		public static ModSoundDefinition RegisterSound(ModSoundDefinition theDef)
		{
			string owner, local, normalized;
			ValidateSoundDefinitionCore(theDef, out owner, out local, out normalized);
			theDef.DefaultVolume = Math.Max(0f, Math.Min(1f, theDef.DefaultVolume));
			theDef.OwnerId = owner;
			theDef.Id = local;
			theDef.NamespacedId = owner + ":" + local;
			theDef.Path = normalized;
			theDef.IsActive = true;
			Entry entry = new Entry { Def = theDef };
			lock (sLock)
			{
				Entry old;
				if (sEntries.TryGetValue(theDef.NamespacedId, out old)) RetireLocked(old);
				sEntries[theDef.NamespacedId] = entry;
				int count = 0;
				foreach (Entry e in sEntries.Values)
					if (string.Equals(e.Def.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) count++;
				if (count > SuggestedSoundBudget) Log("owner " + owner + " has " + count + " sounds (suggested budget " + SuggestedSoundBudget + ")");
			}
			return theDef;
		}

		private static void StopVoiceLocked(Voice voice)
		{
			if (voice == null) return;
			try { voice.Instance.Stop(); } catch { }
			try { voice.Instance.Dispose(); } catch { }
			if (voice.Entry != null)
			{
				voice.Entry.Voices.Remove(voice);
				voice.Entry.RefCount = Math.Max(0, voice.Entry.RefCount - 1);
			}
			sVoices.Remove(voice);
		}

		private static void DisposeEntry(Entry e)
		{
			if (e == null) return;
			if (e.Effect != null)
			{
				try { e.Effect.Dispose(); } catch { }
				e.Effect = null;
			}
			e.Failed = true;
		}

		private static void RetireLocked(Entry e)
		{
			if (e == null) return;
			e.Removed = true;
			if (e.Def != null) e.Def.IsActive = false;
			for (int i = e.Voices.Count - 1; i >= 0; i--) StopVoiceLocked(e.Voices[i]);
			if (e.RefCount <= 0) DisposeEntry(e);
		}

		public static bool UnregisterSound(string soundId)
		{
			string key = Key(soundId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry old;
				if (!sEntries.TryGetValue(key, out old)) return false;
				sEntries.Remove(key);
				RetireLocked(old);
				return true;
			}
		}

		public static ModSoundDefinition GetSoundById(string soundId)
		{
			ModSoundDefinition d;
			TryGetSoundById(soundId, out d);
			return d;
		}

		public static bool TryGetSoundById(string soundId, out ModSoundDefinition def)
		{
			def = null;
			string key = Key(soundId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry e;
				if (sEntries.TryGetValue(key, out e)) { def = e.Def; return true; }
			}
			return false;
		}

		public static void RemoveSoundsByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
					if (string.Equals(kv.Value.Def.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry e = sEntries[keys[i]];
					sEntries.Remove(keys[i]);
					RetireLocked(e);
				}
			}
		}

		public static string[] GetSoundIdsByOwner(string ownerId)
		{
			List<string> ids = new List<string>();
			lock (sLock)
			{
				foreach (Entry e in sEntries.Values)
					if (string.Equals(e.Def.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) ids.Add(e.Def.Id);
			}
			return ids.ToArray();
		}

		private static void LoadLocked(Entry e)
		{
			if (e == null || e.Removed || e.Failed || e.Effect != null || e.Attempted) return;
			e.Attempted = true;
			try
			{
				string root = System.IO.Path.GetFullPath(System.IO.Path.Combine(ModsRoot, e.Def.OwnerId, "art", "sounds"));
				string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, e.Def.Path.Replace('/', System.IO.Path.DirectorySeparatorChar)));
				if (!full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
				{
					e.Failed = true;
					Log("path escapes sound root: " + e.Def.NamespacedId);
					return;
				}
				if (!File.Exists(full)) { e.Failed = true; Log("sound file not found: " + full); return; }
				using (FileStream fs = File.OpenRead(full))
				{
					e.Effect = SoundEffect.FromStream(fs);
				}
				if (e.Effect == null) { e.Failed = true; Log("failed to decode " + e.Def.NamespacedId); }
			}
			catch (Exception ex)
			{
				e.Failed = true;
				e.Effect = null;
				Log("failed to load " + e.Def.NamespacedId + ": " + ex.Message);
			}
		}

		private static float MasterSfxVolume()
		{
			try
			{
				SexyAppBase app = GlobalStaticVars.gSexyAppBase;
				if (app == null) return 1f;
				float v = (float)app.mSfxVolume;
				return float.IsNaN(v) || float.IsInfinity(v) ? 0f : Math.Max(0f, Math.Min(1f, v));
			}
			catch { return 1f; }
		}

		private static void PruneFinishedLocked()
		{
			for (int i = sVoices.Count - 1; i >= 0; i--)
			{
				Voice v = sVoices[i];
				bool finished = true;
				try { finished = v.Instance == null || v.Instance.State != SoundState.Playing; }
				catch { finished = true; }
				if (finished) StopVoiceLocked(v);
			}
		}

		private static Voice OldestVoiceLocked(Entry onlyEntry)
		{
			Voice oldest = null;
			for (int i = 0; i < sVoices.Count; i++)
			{
				Voice v = sVoices[i];
				if (onlyEntry != null && !ReferenceEquals(v.Entry, onlyEntry)) continue;
				if (oldest == null || v.Sequence < oldest.Sequence) oldest = v;
			}
			return oldest;
		}

		private static void PlayLocked(Entry e, float pitch, float volume)
		{
			if (e == null || e.Removed || e.Def == null) return;
			LoadLocked(e);
			if (e.Effect == null) return;
			PruneFinishedLocked();
			if (sVoices.Count >= MaxVoices) StopVoiceLocked(OldestVoiceLocked(null));
			while (e.Voices.Count >= MaxVoicesPerSound) StopVoiceLocked(OldestVoiceLocked(e));
			SoundEffectInstance instance = null;
			try
			{
				instance = e.Effect.CreateInstance();
				if (instance == null) return;
				float p = float.IsNaN(pitch) || float.IsInfinity(pitch) ? 1f : Math.Max(0.5f, Math.Min(2f, pitch));
				float v = float.IsNaN(volume) || float.IsInfinity(volume) ? 0f : Math.Max(0f, Math.Min(1f, volume));
				// The public parameter is a frequency multiplier; XAudio's Pitch is in semitones.
				instance.Pitch = (float)(12.0 * Math.Log(p, 2.0));
				instance.Volume = Math.Max(0f, Math.Min(1f, v * e.Def.DefaultVolume * MasterSfxVolume()));
				instance.Pan = 0f;
				instance.IsLooped = false;
				instance.Play();
				Voice voice = new Voice { Entry = e, Instance = instance, Sequence = ++sNextSequence };
				e.Voices.Add(voice);
				e.RefCount++;
				sVoices.Add(voice);
			}
			catch (Exception ex)
			{
				try { if (instance != null) instance.Dispose(); } catch { }
				Log("play failed for " + e.Def.NamespacedId + ": " + ex.Message);
			}
		}

		internal static void PlayInternal(string soundId, float pitch, float volume)
		{
			string key = Key(soundId);
			if (key.Length == 0) return;
			int colon = key.IndexOf(':');
			string logical = colon > 0 ? key.Substring(0, colon) + ":sound/" + key.Substring(colon + 1) : "pvz:sound/" + key;
			try { if (Lawn.ResourcePacks.ResourcePackManager.TryPlaySoundOverride(logical, pitch, volume)) return; } catch { }
			lock (sLock)
			{
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) { Log("sound not registered: " + key); return; }
				PlayLocked(e, pitch, volume);
			}
		}

		internal static void StopAllInternal(string soundId)
		{
			lock (sLock)
			{
				if (string.IsNullOrEmpty(soundId))
				{
					for (int i = sVoices.Count - 1; i >= 0; i--) StopVoiceLocked(sVoices[i]);
					return;
				}
				string key = Key(soundId);
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) return;
				for (int i = e.Voices.Count - 1; i >= 0; i--) StopVoiceLocked(e.Voices[i]);
			}
		}

		internal static bool IsPlayingInternal(string soundId)
		{
			string key = Key(soundId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) return false;
				PruneFinishedLocked();
				for (int i = 0; i < e.Voices.Count; i++)
				{
					try { if (e.Voices[i].Instance.State == SoundState.Playing) return true; }
					catch { }
				}
				return false;
			}
		}

		internal static void Tick()
		{
			lock (sLock) { PruneFinishedLocked(); }
		}
	}

	/// <summary>Play one-shot MOD sounds or stop/inspect currently playing voices. Safe to call from any MOD callback.</summary>
	public static class ModAudioApi
	{
		/// <summary>Play once (pooled). Unregistered or undecodable sounds log and stay silent.</summary>
		/// <param name="pitch">Playback pitch multiplier, clamped to 0.5..2.0.</param>
		/// <param name="volume">Extra volume 0..1, multiplied by the definition's DefaultVolume.</param>
		public static void Play(string soundId, float pitch = 1f, float volume = 1f)
		{
			try { ModSoundRegistry.PlayInternal(soundId, pitch, volume); }
			catch (Exception ex) { ModDiagnostics.Log("Sound", "Play failed: " + ex.Message); }
		}

		/// <summary>Stops all voices of a sound, or every MOD voice when soundId is null.</summary>
		public static void StopAll(string soundId = null)
		{
			try { ModSoundRegistry.StopAllInternal(soundId); } catch { }
		}

		/// <summary>True while at least one pooled voice of the sound is playing.</summary>
		public static bool IsPlaying(string soundId)
		{
			try { return ModSoundRegistry.IsPlayingInternal(soundId); } catch { return false; }
		}

		/// <summary>Per-frame housekeeping for MOD sounds and music fades.</summary>
		internal static void Tick(float theDeltaSeconds)
		{
			ModSoundRegistry.Tick();
			ModMusicApi.Tick(theDeltaSeconds);
		}
	}
}
