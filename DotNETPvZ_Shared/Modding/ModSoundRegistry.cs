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
	/// <summary>Internal voice backend seam; production wraps MonoGame SoundEffectInstance, selftests may inject a deterministic state machine.</summary>
	internal interface IModSoundVoice : IDisposable
	{
		float Pitch { get; set; }
		float Volume { get; set; }
		float Pan { get; set; }
		bool IsLooped { get; set; }
		SoundState State { get; }
		void Play();
		void Pause();
		void Resume();
		void Stop();
	}

	internal sealed class RealModSoundVoice : IModSoundVoice
	{
		private readonly SoundEffectInstance mInstance;
		internal RealModSoundVoice(SoundEffectInstance theInstance) { this.mInstance = theInstance; }
		public float Pitch { get { return this.mInstance.Pitch; } set { this.mInstance.Pitch = value; } }
		public float Volume { get { return this.mInstance.Volume; } set { this.mInstance.Volume = value; } }
		public float Pan { get { return this.mInstance.Pan; } set { this.mInstance.Pan = value; } }
		public bool IsLooped { get { return this.mInstance.IsLooped; } set { this.mInstance.IsLooped = value; } }
		public SoundState State { get { return this.mInstance.State; } }
		public void Play() { this.mInstance.Play(); }
		public void Pause() { this.mInstance.Pause(); }
		public void Resume() { this.mInstance.Resume(); }
		public void Stop() { this.mInstance.Stop(); }
		public void Dispose() { this.mInstance.Dispose(); }
	}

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
			public IModSoundVoice Instance;
			public long Sequence;
			public bool Looping;
			public bool Paused;
			public int Handle;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<Voice> sVoices = new List<Voice>();
		private static readonly Dictionary<int, Voice> sLoopHandles = new Dictionary<int, Voice>();
		private static long sNextSequence;
		private static int sNextLoopHandle;
		private static Func<SoundEffect, IModSoundVoice> sVoiceFactoryForTest;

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
				if (sEntries.TryGetValue(theDef.NamespacedId, out old))
				{
					if (object.ReferenceEquals(old.Def, theDef)) { theDef.IsActive = true; return theDef; }
					RetireLocked(old);
				}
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
			if (voice.Looping && voice.Handle != 0)
			{
				Voice mapped;
				if (sLoopHandles.TryGetValue(voice.Handle, out mapped) && ReferenceEquals(mapped, voice)) sLoopHandles.Remove(voice.Handle);
				voice.Handle = 0;
			}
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
				if (v != null && v.Looping && v.Paused) continue;
				try { finished = v.Instance == null || v.Instance.State != SoundState.Playing; }
				catch { finished = true; }
				if (finished) StopVoiceLocked(v);
			}
		}

		private static Voice OldestVoiceLocked(Entry onlyEntry, bool onlyOneShot = false)
		{
			Voice oldest = null;
			for (int i = 0; i < sVoices.Count; i++)
			{
				Voice v = sVoices[i];
				if (onlyEntry != null && !ReferenceEquals(v.Entry, onlyEntry)) continue;
				if (onlyOneShot && v.Looping) continue;
				if (oldest == null || v.Sequence < oldest.Sequence) oldest = v;
			}
			return oldest;
		}

		private static SoundEffect EffectiveEffectLocked(Entry e)
		{
			if (e == null || e.Removed || e.Def == null) return null;
			try
			{
				SoundEffect packEffect;
				if (Lawn.ResourcePacks.ResourcePackManager.TryGetSound(e.Def.NamespacedId.Replace(":", ":sound/"), out packEffect) && packEffect != null) return packEffect;
			}
			catch { }
			LoadLocked(e);
			return e.Effect;
		}

		private static bool CreateVoiceLocked(Entry e, float pitch, float volume, bool looping, out Voice created)
		{
			created = null;
			if (e == null || e.Removed || e.Def == null) return false;
			SoundEffect effect = EffectiveEffectLocked(e);
			if (effect == null) return false;
			PruneFinishedLocked();
			// 循环声部由调用方显式持有：一次性播放不得挤掉循环；池满时只回收一次性声部，全是循环则安全失败。
			while (sVoices.Count >= MaxVoices)
			{
				Voice old = OldestVoiceLocked(null, true);
				if (old == null) return false;
				StopVoiceLocked(old);
			}
			while (e.Voices.Count >= MaxVoicesPerSound)
			{
				Voice old = OldestVoiceLocked(e, true);
				if (old == null) return false;
				StopVoiceLocked(old);
			}
			IModSoundVoice instance = null;
			try
			{
				Func<SoundEffect, IModSoundVoice> factory = sVoiceFactoryForTest;
				if (factory != null) instance = factory(effect);
				else
				{
					SoundEffectInstance real = effect.CreateInstance();
					if (real != null) instance = new RealModSoundVoice(real);
				}
				if (instance == null) return false;
				float p = float.IsNaN(pitch) || float.IsInfinity(pitch) ? 1f : Math.Max(0.5f, Math.Min(2f, pitch));
				float v = float.IsNaN(volume) || float.IsInfinity(volume) ? 0f : Math.Max(0f, Math.Min(1f, volume));
				// The public parameter is a frequency multiplier; XAudio's Pitch is in semitones.
				instance.Pitch = (float)(12.0 * Math.Log(p, 2.0));
				instance.Volume = Math.Max(0f, Math.Min(1f, v * e.Def.DefaultVolume * MasterSfxVolume()));
				instance.Pan = 0f;
				instance.IsLooped = looping;
				instance.Play();
				int handle = 0;
				if (looping)
				{
					do { sNextLoopHandle++; if (sNextLoopHandle == 0) sNextLoopHandle = 1; } while (sLoopHandles.ContainsKey(sNextLoopHandle));
					handle = sNextLoopHandle;
				}
				Voice voice = new Voice { Entry = e, Instance = instance, Sequence = ++sNextSequence, Looping = looping, Handle = handle };
				e.Voices.Add(voice);
				e.RefCount++;
				sVoices.Add(voice);
				if (looping) sLoopHandles[handle] = voice;
				created = voice;
				return true;
			}
			catch (Exception ex)
			{
				try { if (instance != null) instance.Dispose(); } catch { }
				Log("play failed for " + e.Def.NamespacedId + ": " + ex.Message);
				return false;
			}
		}

		private static void PlayLocked(Entry e, float pitch, float volume)
		{
			Voice ignored;
			CreateVoiceLocked(e, pitch, volume, false, out ignored);
		}

		internal static void SetVoiceFactoryForSelfTest(Func<SoundEffect, IModSoundVoice> theFactory)
		{
			lock (sLock) { sVoiceFactoryForTest = theFactory; }
		}

		internal static void PlayInternal(string soundId, float pitch, float volume)
		{
			string key = Key(soundId);
			if (key.Length == 0) return;
			lock (sLock)
			{
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) { Log("sound not registered: " + key); return; }
				PlayLocked(e, pitch, volume);
			}
		}

		internal static int PlayLoopInternal(string soundId, float pitch, float volume)
		{
			string key = Key(soundId);
			if (key.Length == 0) return 0;
			lock (sLock)
			{
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) { Log("sound not registered: " + key); return 0; }
				Voice voice;
				if (!CreateVoiceLocked(e, pitch, volume, true, out voice)) return 0;
				return voice.Handle;
			}
		}

		private static Voice FindLoopLocked(int handle)
		{
			if (handle <= 0) return null;
			PruneFinishedLocked();
			Voice v;
			if (!sLoopHandles.TryGetValue(handle, out v) || v == null || !v.Looping || v.Entry == null || v.Entry.Removed) return null;
			return v;
		}

		internal static bool StopLoopInternal(int handle)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				if (v == null) return false;
				StopVoiceLocked(v);
				return true;
			}
		}

		internal static void StopLoopsInternal(string soundId = null)
		{
			lock (sLock)
			{
				string key = string.IsNullOrEmpty(soundId) ? null : Key(soundId);
				for (int i = sVoices.Count - 1; i >= 0; i--)
				{
					Voice v = sVoices[i];
					if (!v.Looping) continue;
					if (key != null && (v.Entry == null || v.Entry.Def == null || !string.Equals(v.Entry.Def.NamespacedId, key, StringComparison.OrdinalIgnoreCase))) continue;
					StopVoiceLocked(v);
				}
			}
		}

		internal static bool PauseLoopInternal(int handle)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				if (v == null) return false;
				if (v.Paused) return true;
				try
				{
					if (v.Instance.State == SoundState.Playing) v.Instance.Pause();
					v.Paused = true;
					return true;
				}
				catch { return false; }
			}
		}

		internal static bool ResumeLoopInternal(int handle)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				if (v == null) return false;
				if (!v.Paused) return true;
				try
				{
					if (v.Instance.State == SoundState.Paused) v.Instance.Resume();
					v.Paused = false;
					return true;
				}
				catch { return false; }
			}
		}

		internal static bool IsLoopAliveInternal(int handle)
		{
			lock (sLock) { return FindLoopLocked(handle) != null; }
		}

		internal static bool IsLoopPlayingInternal(int handle)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				if (v == null || v.Paused) return false;
				try { return v.Instance.State == SoundState.Playing; } catch { return false; }
			}
		}

		internal static bool IsLoopPausedInternal(int handle)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				return v != null && v.Paused;
			}
		}

		internal static bool SetLoopVolumeInternal(int handle, float volume)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				if (v == null) return false;
				try
				{
					float x = float.IsNaN(volume) || float.IsInfinity(volume) ? 0f : Math.Max(0f, Math.Min(1f, volume));
					v.Instance.Volume = Math.Max(0f, Math.Min(1f, x * v.Entry.Def.DefaultVolume * MasterSfxVolume()));
					return true;
				}
				catch { return false; }
			}
		}

		internal static bool SetLoopPitchInternal(int handle, float pitch)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				if (v == null) return false;
				try
				{
					float p = float.IsNaN(pitch) || float.IsInfinity(pitch) ? 1f : Math.Max(0.5f, Math.Min(2f, pitch));
					v.Instance.Pitch = (float)(12.0 * Math.Log(p, 2.0));
					return true;
				}
				catch { return false; }
			}
		}

		internal static bool SetLoopPanInternal(int handle, float pan)
		{
			lock (sLock)
			{
				Voice v = FindLoopLocked(handle);
				if (v == null) return false;
				try
				{
					float p = float.IsNaN(pan) || float.IsInfinity(pan) ? 0f : Math.Max(-1f, Math.Min(1f, pan));
					v.Instance.Pan = p;
					return true;
				}
				catch { return false; }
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

	/// <summary>Play one-shot or explicitly controlled looping MOD sounds, adjust loops and stop/inspect voices. Safe to call from any MOD callback.</summary>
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

		/// <summary>
		/// Starts a looping MOD sound and returns its unique handle (&gt; 0), or 0 when the sound is unregistered/undecodable or all 32 pooled voices / 8 per-sound slots are held by loops.
		/// The handle stays valid through PauseLoop/ResumeLoop and volume/pitch/pan changes until StopLoop, StopAll/StopLoops, unregister/reload or playback failure.
		/// </summary>
		public static int PlayLoop(string soundId, float pitch = 1f, float volume = 1f)
		{
			try { return ModSoundRegistry.PlayLoopInternal(soundId, pitch, volume); }
			catch (Exception ex) { ModDiagnostics.Log("Sound", "PlayLoop failed: " + ex.Message); return 0; }
		}

		/// <summary>Stops one loop handle. Returns true only when the handle was alive; repeated calls return false.</summary>
		public static bool StopLoop(int handle)
		{
			try { return ModSoundRegistry.StopLoopInternal(handle); } catch { return false; }
		}

		/// <summary>Stops all looping voices of soundId, or every MOD looping voice when soundId is null. Does not stop one-shot voices.</summary>
		public static void StopLoops(string soundId = null)
		{
			try { ModSoundRegistry.StopLoopsInternal(soundId); } catch { }
		}

		/// <summary>Pauses a loop without releasing its voice/handle. Returns false for an invalid/stopped handle.</summary>
		public static bool PauseLoop(int handle)
		{
			try { return ModSoundRegistry.PauseLoopInternal(handle); } catch { return false; }
		}

		/// <summary>Resumes a paused loop. Returns false for an invalid/stopped handle.</summary>
		public static bool ResumeLoop(int handle)
		{
			try { return ModSoundRegistry.ResumeLoopInternal(handle); } catch { return false; }
		}

		/// <summary>True while the loop handle is registered and not stopped (paused loops remain alive).</summary>
		public static bool IsLoopAlive(int handle)
		{
			try { return ModSoundRegistry.IsLoopAliveInternal(handle); } catch { return false; }
		}

		/// <summary>True only while the loop handle is actively playing (false when paused or stopped).</summary>
		public static bool IsLoopPlaying(int handle)
		{
			try { return ModSoundRegistry.IsLoopPlayingInternal(handle); } catch { return false; }
		}

		/// <summary>True when the loop handle exists and is paused.</summary>
		public static bool IsLoopPaused(int handle)
		{
			try { return ModSoundRegistry.IsLoopPausedInternal(handle); } catch { return false; }
		}

		/// <summary>Updates loop volume multiplier 0..1 (multiplied by the definition DefaultVolume and game SFX volume). NaN/Infinity/clamping follow Play.</summary>
		public static bool SetLoopVolume(int handle, float volume)
		{
			try { return ModSoundRegistry.SetLoopVolumeInternal(handle, volume); } catch { return false; }
		}

		/// <summary>Updates loop pitch frequency multiplier clamped to 0.5..2.0 (NaN/Infinity fall back to 1.0).</summary>
		public static bool SetLoopPitch(int handle, float pitch)
		{
			try { return ModSoundRegistry.SetLoopPitchInternal(handle, pitch); } catch { return false; }
		}

		/// <summary>Updates loop stereo pan -1.0 (left) .. 1.0 (right); clamps out-of-range values, NaN/Infinity to center.</summary>
		public static bool SetLoopPan(int handle, float pan)
		{
			try { return ModSoundRegistry.SetLoopPanInternal(handle, pan); } catch { return false; }
		}

		/// <summary>Stops all voices of a sound (including loops), or every MOD voice when soundId is null. Music is separate.</summary>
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
