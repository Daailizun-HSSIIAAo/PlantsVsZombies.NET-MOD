// Public, owner-scoped particle definitions backed by the game's own
// TodParticleHolder. Unlike the legacy fixed ParticleEffect enum, the holder's
// AllocParticleSystemFromDef accepts definitions assembled at runtime.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>One time/value point of an engine float track (engine time is 1/100 s).</summary>
	public sealed class ModKeyframe
	{
		public float Time;
		public float Value;
	}

	public enum ModParticleEmitterType
	{
		Box,
		Circle,
		BoxPath,
		CirclePath,
		CircleEvenSpacing
	}

	/// <summary>Public subset of TodEmitterDefinition. Keyframe values use engine units.</summary>
	public sealed class ModParticleEmitter
	{
		public string Name = string.Empty;
		public string ImageId;
		public int ImageRow;
		public int ImageCol;
		public int ImageFrames = 1;
		public bool Animated;
		public ModParticleEmitterType EmitterType = ModParticleEmitterType.Box;
		public List<ModKeyframe> SystemDuration = new List<ModKeyframe>();
		public List<ModKeyframe> CrossFadeDuration = new List<ModKeyframe>();
		public List<ModKeyframe> SpawnRate = new List<ModKeyframe>();
		public int SpawnMinActive = 1;
		public int SpawnMaxActive = 64;
		public int SpawnMaxLaunched;
		public List<ModKeyframe> EmitterRadius = new List<ModKeyframe>();
		public float EmitterOffsetX;
		public float EmitterOffsetY;
		public float EmitterBoxX = 16f;
		public float EmitterBoxY = 16f;
		public List<ModKeyframe> ParticleDuration = new List<ModKeyframe>();
		public float LaunchSpeed = 1f;
		public float LaunchAngle;
		public List<ModKeyframe> SystemRed = new List<ModKeyframe>();
		public List<ModKeyframe> SystemGreen = new List<ModKeyframe>();
		public List<ModKeyframe> SystemBlue = new List<ModKeyframe>();
		public List<ModKeyframe> SystemAlpha = new List<ModKeyframe>();
		public List<ModKeyframe> SystemBrightness = new List<ModKeyframe>();
	}

	public sealed class ModParticleDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public List<ModParticleEmitter> Emitters = new List<ModParticleEmitter>();
	}

	public static class ModParticleRegistry
	{
		private sealed class Entry
		{
			public ModParticleDefinition Def;
			public TodParticleDefinition Engine;
			public readonly List<Image> Images = new List<Image>();
		}

		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static readonly object sLock = new object();
		private static string Owner { get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; } }
		private static string Key(string id)
		{
			if (string.IsNullOrEmpty(id)) return string.Empty;
			id = id.Trim();
			return id.IndexOf(':') >= 0 ? id : Owner + ":" + id;
		}
		private static void Log(string s) { ModDiagnostics.Log("Particle", s); }

		/// <summary>纯校验：复用注册规则检查定义，但不修改注册表/定义对象、不构建引擎。无效时抛 ArgumentException。</summary>
		public static void ValidateParticleDefinition(ModParticleDefinition theDef)
		{
			string owner, local;
			ValidateParticleDefinitionCore(theDef, out owner, out local);
		}

		private static void ValidateParticleDefinitionCore(ModParticleDefinition theDef, out string owner, out string local)
		{
			if (theDef == null) throw new ArgumentNullException("theDef");
			local = (theDef.Id ?? string.Empty).Trim();
			if (local.Length == 0 || local.StartsWith(":", StringComparison.Ordinal) || local.EndsWith(":", StringComparison.Ordinal))
				throw new ArgumentException("Particle Id is required", "theDef");
			owner = Owner;
			int colon = local.IndexOf(':');
			if (colon > 0) { owner = local.Substring(0, colon); local = local.Substring(colon + 1); }
			if (theDef.Emitters == null || theDef.Emitters.Count == 0)
				throw new ArgumentException("At least one emitter is required", "theDef");
			for (int i = 0; i < theDef.Emitters.Count; i++)
			{
				ModParticleEmitter e = theDef.Emitters[i];
				if (e == null) throw new ArgumentException("Emitter cannot be null", "theDef");
				if (e.ImageFrames < 1) throw new ArgumentException("ImageFrames must be at least 1", "theDef");
				if (e.ImageRow < 0 || e.ImageCol < 0) throw new ArgumentException("ImageRow/ImageCol cannot be negative", "theDef");
				ValidateTrack(e.SystemDuration, "SystemDuration");
				ValidateTrack(e.CrossFadeDuration, "CrossFadeDuration");
				ValidateTrack(e.SpawnRate, "SpawnRate");
				ValidateTrack(e.EmitterRadius, "EmitterRadius");
				ValidateTrack(e.ParticleDuration, "ParticleDuration");
				ValidateTrack(e.SystemRed, "SystemRed"); ValidateTrack(e.SystemGreen, "SystemGreen");
				ValidateTrack(e.SystemBlue, "SystemBlue"); ValidateTrack(e.SystemAlpha, "SystemAlpha");
				ValidateTrack(e.SystemBrightness, "SystemBrightness");
				if (!IsFinite(e.EmitterOffsetX) || !IsFinite(e.EmitterOffsetY) || !IsFinite(e.EmitterBoxX) || !IsFinite(e.EmitterBoxY)
					|| !IsFinite(e.LaunchSpeed) || !IsFinite(e.LaunchAngle))
					throw new ArgumentException("Emitter numeric values must be finite", "theDef");
			}
		}

		public static ModParticleDefinition RegisterParticle(ModParticleDefinition theDef)
		{
			string owner, local;
			ValidateParticleDefinitionCore(theDef, out owner, out local);
			theDef.OwnerId = owner;
			theDef.Id = local;
			theDef.NamespacedId = owner + ":" + local;
			theDef.IsActive = true;
			lock (sLock)
			{
				Entry same;
				if (sEntries.TryGetValue(theDef.NamespacedId, out same) && same != null && object.ReferenceEquals(same.Def, theDef)) { theDef.IsActive = true; return theDef; }
			}
			Entry fresh = new Entry { Def = theDef };
			BuildEngine(fresh);
			lock (sLock)
			{
				Entry old;
				if (sEntries.TryGetValue(theDef.NamespacedId, out old))
				{
					if (object.ReferenceEquals(old.Def, theDef)) { theDef.IsActive = true; return theDef; }
					old.Def.IsActive = false;
					ModParticleApi.KillByDefinition(old.Engine);
					Release(old);
				}
				sEntries[theDef.NamespacedId] = fresh;
			}
			if (sEntries.Count > 0 && CountOwner(owner) > 64) Log("owner='" + owner + "' exceeds the suggested 64 particle definitions");
			return theDef;
		}

		private static bool IsFinite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }
		private static void ValidateTrack(List<ModKeyframe> t, string name)
		{
			if (t == null) return;
			for (int i = 0; i < t.Count; i++)
			{
				if (t[i] == null || !IsFinite(t[i].Time) || !IsFinite(t[i].Value))
					throw new ArgumentException(name + " contains null or non-finite keyframes", "theDef");
			}
		}
		private static int CountOwner(string owner)
		{
			int n = 0; foreach (Entry e in sEntries.Values) if (string.Equals(e.Def.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) n++;
			return n;
		}
		private static void Release(Entry e)
		{
			if (e == null) return;
			for (int i = 0; i < e.Images.Count; i++)
			{
				try { ModArtRegistry.ReleaseParticleImage(e.Images[i]); } catch { }
			}
			e.Images.Clear();
		}

		private static void BuildEngine(Entry entry)
		{
			List<TodEmitterDefinition> defs = new List<TodEmitterDefinition>();
			for (int i = 0; i < entry.Def.Emitters.Count; i++)
			{
				ModParticleEmitter src = entry.Def.Emitters[i];
				Image img = ModArtRegistry.AcquireParticleImage(src.ImageId);
				if (img == null) { Log("image resolution failed for '" + entry.Def.NamespacedId + "' emitter '" + src.Name + "'"); continue; }
				entry.Images.Add(img);
				TodEmitterDefinition dst = new TodEmitterDefinition();
				dst.mName = src.Name ?? string.Empty;
				dst.mImage = img;
				dst.mImageRow = src.ImageRow;
				dst.mImageCol = src.ImageCol;
				dst.mImageFrames = src.ImageFrames;
				dst.mAnimated = src.Animated ? 1 : 0;
				dst.mEmitterType = (EmitterType)(int)src.EmitterType;
				Track(ref dst.mSystemDuration, src.SystemDuration, 0f);
				Track(ref dst.mCrossFadeDuration, src.CrossFadeDuration, 0f);
				Track(ref dst.mSpawnRate, src.SpawnRate, 0f);
				Default(ref dst.mSpawnMinActive, src.SpawnMinActive);
				Default(ref dst.mSpawnMaxActive, src.SpawnMaxActive);
				Default(ref dst.mSpawnMaxLaunched, src.SpawnMaxLaunched);
				Track(ref dst.mEmitterRadius, src.EmitterRadius, 0f);
				Default(ref dst.mEmitterOffsetX, src.EmitterOffsetX);
				Default(ref dst.mEmitterOffsetY, src.EmitterOffsetY);
				Default(ref dst.mEmitterBoxX, src.EmitterBoxX);
				Default(ref dst.mEmitterBoxY, src.EmitterBoxY);
				Track(ref dst.mParticleDuration, src.ParticleDuration, 100f);
				Track(ref dst.mLaunchSpeed, null, src.LaunchSpeed);
				Track(ref dst.mLaunchAngle, null, src.LaunchAngle);
				Track(ref dst.mSystemRed, src.SystemRed, 1f);
				Track(ref dst.mSystemGreen, src.SystemGreen, 1f);
				Track(ref dst.mSystemBlue, src.SystemBlue, 1f);
				Track(ref dst.mSystemAlpha, src.SystemAlpha, 1f);
				Track(ref dst.mSystemBrightness, src.SystemBrightness, 1f);
				Default(ref dst.mParticleRed, 1f); Default(ref dst.mParticleGreen, 1f); Default(ref dst.mParticleBlue, 1f);
				Default(ref dst.mParticleAlpha, 1f); Default(ref dst.mParticleBrightness, 1f);
				Default(ref dst.mParticleScale, 1f); Default(ref dst.mParticleStretch, 1f);
				Default(ref dst.mAnimationRate, src.Animated ? 1f : 0f);
				defs.Add(dst);
			}
			entry.Engine = new TodParticleDefinition();
			entry.Engine.mEmitterDefs = defs.ToArray();
			entry.Engine.mEmitterDefCount = defs.Count;
		}
		private static void Default(ref FloatParameterTrack t, float value)
		{
			try { Definition.FloatTrackSetDefault(ref t, value); } catch { }
		}
		private static void Track(ref FloatParameterTrack t, List<ModKeyframe> frames, float fallback)
		{
			if (frames == null || frames.Count == 0) { Default(ref t, fallback); return; }
			ModKeyframe[] copy = frames.ToArray();
			Array.Sort(copy, delegate(ModKeyframe a, ModKeyframe b) { return a.Time.CompareTo(b.Time); });
			t.mCountNodes = copy.Length;
			t.mNodes = new FloatParameterTrackNode[copy.Length];
			for (int i = 0; i < copy.Length; i++)
			{
				FloatParameterTrackNode node = new FloatParameterTrackNode();
				node.mTime = copy[i].Time;
				node.mLowValue = copy[i].Value;
				node.mHighValue = copy[i].Value;
				node.mCurveType = TodCurves.CURVE_LINEAR;
				node.mDistribution = TodCurves.CURVE_LINEAR;
				t.mNodes[i] = node;
			}
			// FloatTrackIsSet deliberately treats a lone constant node as "unset".
			// Keep even a single authored keyframe visible to the engine.
			if (t.mNodes[0].mCurveType == TodCurves.CURVE_CONSTANT) t.mNodes[0].mCurveType = TodCurves.CURVE_LINEAR;
		}

		public static bool UnregisterParticle(string particleId)
		{
			string key = Key(particleId); if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry old;
				if (!sEntries.TryGetValue(key, out old)) return false;
				sEntries.Remove(key);
				old.Def.IsActive = false;
				ModParticleApi.KillByDefinition(old.Engine);
				Release(old);
				return true;
			}
		}
		public static ModParticleDefinition GetParticleById(string particleId)
		{
			string key = Key(particleId); if (key.Length == 0) return null;
			lock (sLock) { Entry e; return sEntries.TryGetValue(key, out e) ? e.Def : null; }
		}
		public static string[] GetParticleIdsByOwner(string ownerId)
		{
			List<string> ids = new List<string>();
			if (string.IsNullOrEmpty(ownerId)) return ids.ToArray();
			lock (sLock)
			{
				foreach (Entry e in sEntries.Values)
					if (string.Equals(e.Def.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) ids.Add(e.Def.Id);
			}
			return ids.ToArray();
		}
		public static void RemoveParticlesByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
					if (string.Equals(kv.Value.Def.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry e = sEntries[keys[i]]; sEntries.Remove(keys[i]); e.Def.IsActive = false;
					ModParticleApi.KillByDefinition(e.Engine); Release(e);
				}
			}
		}
		internal static TodParticleDefinition ResolveEngineDefinition(string particleId, out string resolvedKey)
		{
			resolvedKey = Key(particleId);
			lock (sLock) { Entry e; return resolvedKey.Length > 0 && sEntries.TryGetValue(resolvedKey, out e) ? e.Engine : null; }
		}
	}

	public static class ModParticleApi
	{
		private sealed class Live { public TodParticleSystem System; public string Key; public int Generation; }
		private static readonly Dictionary<int, Live> sLive = new Dictionary<int, Live>();
		private static int sNextHandle = 0x40000000;

		private static bool IsEngineAlive(TodParticleSystem s, int expectedGeneration)
		{
			try
			{
				if (s == null || !s.mActive || s.mDead || expectedGeneration == 0 || s.mModGeneration != expectedGeneration) return false;
				EffectSystem fx = EffectSystem.gEffectSystem;
				return fx != null && fx.mParticleHolder != null && fx.mParticleHolder.mParticleSystems.Contains(s);
			}
			catch { return false; }
		}
		internal static void KillByDefinition(TodParticleDefinition def)
		{
			List<int> handles = new List<int>();
			foreach (KeyValuePair<int, Live> kv in sLive)
				if (ReferenceEquals(kv.Value.System.mParticleDef, def) && IsEngineAlive(kv.Value.System, kv.Value.Generation)) handles.Add(kv.Key);
			for (int i = 0; i < handles.Count; i++) { try { KillParticle(handles[i]); } catch { } }
		}

		/// <summary>Spawns through the game's particle holder; returns 0 when unavailable.</summary>
		public static int SpawnParticle(string particleId, int x, int y, int renderOrder = 0)
		{
			try
			{
				string key; TodParticleDefinition def = ModParticleRegistry.ResolveEngineDefinition(particleId, out key);
				if (def == null || def.mEmitterDefCount == 0) return 0;
				EffectSystem fx = EffectSystem.gEffectSystem;
				if (fx == null || fx.mParticleHolder == null) return 0;
				TodParticleSystem system = fx.mParticleHolder.AllocParticleSystemFromDef(x, y, renderOrder, def, ParticleEffect.PARTICLE_NONE);
				if (system == null) return 0;
				int handle = sNextHandle++;
				system.mModGeneration = handle;
				sLive[handle] = new Live { System = system, Key = key, Generation = handle };
				return handle;
			}
			catch (Exception ex) { ModDiagnostics.Log("Particle", "spawn failed: " + ex.Message); return 0; }
		}
		public static bool KillParticle(int handle)
		{
			try
			{
				Live live;
				if (!sLive.TryGetValue(handle, out live)) return false;
				sLive.Remove(handle);
				if (!IsEngineAlive(live.System, live.Generation)) return false;
				live.System.ParticleSystemDie();
				live.System.mModGeneration = 0;
				return true;
			}
			catch { return false; }
		}
		public static bool IsParticleAlive(int handle)
		{
			Live live;
			if (!sLive.TryGetValue(handle, out live)) return false;
			if (IsEngineAlive(live.System, live.Generation)) return true;
			sLive.Remove(handle);
			return false;
		}
	}
}
