// 数据驱动的 MOD 特效引擎。特效实例位于控件之上的屏幕空间，
// 每个 UIDraw 帧推进一次，并归属于创建它的 MOD。
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>爆发式或持续式粒子/拖尾特效的定义。</summary>
	public sealed class ModParticleEffectDefinition
	{
		public string Id = string.Empty;
		public string Name = string.Empty;
		/// <summary>MOD 自带美术 id 或原版资源图像名。留空时绘制柔和的径向光晕。</summary>
		public string ImageId = string.Empty;
		public int FrameIndex = 0;
		public int MinDurationMs = 250;
		public int MaxDurationMs = 500;
		/// <summary>当 EmissionRatePerSecond 为 0 时一次性发射的粒子数量范围。</summary>
		public int MinParticles = 8;
		public int MaxParticles = 16;
		public int MinSpeed = 20;
		public int MaxSpeed = 90;
		public float MinAngleDegrees = 0f;
		public float MaxAngleDegrees = 360f;
		public float Gravity = 0f;
		/// <summary>每秒按指数衰减的速度阻尼（0 表示无阻力）。</summary>
		public float DragPerSecond = 0.5f;
		public float MinStartSize = 10f;
		public float MaxStartSize = 18f;
		public float EndSizeScale = 0.3f;
		public SexyColor StartColor = new SexyColor(255, 255, 255, 255);
		public SexyColor EndColor = new SexyColor(255, 255, 255, 0);
		/// <summary>0 表示爆发式发射；正数表示按该速率持续发射粒子。</summary>
		public float EmissionRatePerSecond = 0f;
		/// <summary>持续发射的时长；0 表示一直发射到被停止为止。</summary>
		public int EmitDurationMs = 0;
		public bool Additive = false;
		public bool MatchVelocityAngle = false;
		public float MinSpinDegreesPerSecond = 0f;
		public float MaxSpinDegreesPerSecond = 0f;
	}

	/// <summary>公开的粒子/拖尾 API。句柄 0 始终无效。</summary>
	public static class ModEffects
	{
		private sealed class Registered
		{
			public string Owner;
			public string LocalId;
			public string NamespacedId;
			public ModParticleEffectDefinition Def;
			public bool Active;
		}

		private sealed class Particle
		{
			public ModParticleEffectDefinition Def;
			public float X, Y, VX, VY, Age, Duration, StartSize, EndSize, Rotation, Spin;
		}

		private sealed class Instance
		{
			public int Handle;
			public string Owner;
			public Registered Effect;
			public float X, Y, Age, EmitAge;
			public bool Continuous, Emitting, InitialBurstDone;
			public float EmitAccumulator;
			public readonly List<Particle> Particles = new List<Particle>();
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Registered> sDefs = new Dictionary<string, Registered>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<int, Instance> sInstances = new Dictionary<int, Instance>();
		private static int sNextHandle = 1;
		private static readonly Random sRng = new Random(0x50565A);
		private const int MaxParticlesPerInstance = 2048;
		private const int MaxParticlesTotal = 8192;
		private static int sTotalParticles;
		private static string Owner { get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; } }
		private static string Key(string id)
		{
			if (string.IsNullOrEmpty(id)) return string.Empty;
			id = id.Trim();
			return id.IndexOf(':') >= 0 ? id : Owner + ":" + id;
		}

		public static ModParticleEffectDefinition RegisterParticleEffect(ModParticleEffectDefinition theDef)
		{
			if (theDef == null) throw new ArgumentNullException("theDef");
			string local = (theDef.Id ?? string.Empty).Trim();
			if (local.Length == 0) throw new ArgumentException("Effect Id is required", "theDef");
			string owner = Owner;
			int colon = local.IndexOf(':');
			if (colon > 0) { owner = local.Substring(0, colon); local = local.Substring(colon + 1); }
			else if (colon == 0) throw new ArgumentException("Effect Id cannot start with ':'", "theDef");
			if (local.Length == 0) throw new ArgumentException("Effect Id has no local name", "theDef");
			if (theDef.MinDurationMs < 1) theDef.MinDurationMs = 1;
			if (theDef.MaxDurationMs < theDef.MinDurationMs) theDef.MaxDurationMs = theDef.MinDurationMs;
			if (theDef.MinParticles < 1) theDef.MinParticles = 1;
			if (theDef.MinParticles > 500) theDef.MinParticles = 500;
			if (theDef.MaxParticles < theDef.MinParticles) theDef.MaxParticles = theDef.MinParticles;
			if (theDef.MaxParticles > 500) theDef.MaxParticles = 500;
			if (theDef.MaxSpeed < theDef.MinSpeed) theDef.MaxSpeed = theDef.MinSpeed;
			theDef.MinAngleDegrees = FiniteOr(theDef.MinAngleDegrees, 0f);
			theDef.MaxAngleDegrees = FiniteOr(theDef.MaxAngleDegrees, theDef.MinAngleDegrees);
			if (theDef.MaxAngleDegrees < theDef.MinAngleDegrees) theDef.MaxAngleDegrees = theDef.MinAngleDegrees;
			theDef.MinStartSize = Math.Max(0f, FiniteOr(theDef.MinStartSize, 0f));
			theDef.MaxStartSize = Math.Max(theDef.MinStartSize, FiniteOr(theDef.MaxStartSize, theDef.MinStartSize));
			theDef.EndSizeScale = FiniteOr(theDef.EndSizeScale, 1f);
			theDef.Gravity = FiniteOr(theDef.Gravity, 0f);
			theDef.DragPerSecond = FiniteOr(theDef.DragPerSecond, 0f);
			theDef.MinSpinDegreesPerSecond = FiniteOr(theDef.MinSpinDegreesPerSecond, 0f);
			theDef.MaxSpinDegreesPerSecond = FiniteOr(theDef.MaxSpinDegreesPerSecond, theDef.MinSpinDegreesPerSecond);
			if (theDef.MaxSpinDegreesPerSecond < theDef.MinSpinDegreesPerSecond) theDef.MaxSpinDegreesPerSecond = theDef.MinSpinDegreesPerSecond;
			theDef.EmissionRatePerSecond = Math.Max(0f, Math.Min(1000f, FiniteOr(theDef.EmissionRatePerSecond, 0f)));
			if (theDef.EmitDurationMs < 0) theDef.EmitDurationMs = 0;
			Registered reg = new Registered { Owner = owner, LocalId = local, NamespacedId = owner + ":" + local, Def = theDef, Active = true };
			theDef.Id = local;
			theDef.Name = string.IsNullOrEmpty(theDef.Name) ? local : theDef.Name;
			lock (sLock)
			{
				Registered old;
				if (sDefs.TryGetValue(reg.NamespacedId, out old)) old.Active = false;
				sDefs[reg.NamespacedId] = reg;
			}
			return theDef;
		}

		public static bool UnregisterParticleEffect(string theEffectId)
		{
			string key = Key(theEffectId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Registered old;
				if (!sDefs.TryGetValue(key, out old)) return false;
				old.Active = false;
				sDefs.Remove(key);
				return true;
			}
		}

		public static ModParticleEffectDefinition GetParticleEffect(string theEffectId)
		{
			string key = Key(theEffectId);
			if (key.Length == 0) return null;
			lock (sLock)
			{
				Registered r;
				return sDefs.TryGetValue(key, out r) ? r.Def : null;
			}
		}

		public static string[] GetParticleEffectIds(string ownerId)
		{
			List<string> ids = new List<string>();
			lock (sLock)
				foreach (Registered r in sDefs.Values)
					if (string.IsNullOrEmpty(ownerId) || string.Equals(r.Owner, ownerId, StringComparison.OrdinalIgnoreCase)) ids.Add(r.LocalId);
			return ids.ToArray();
		}

		private static float Range(float a, float b) { return a + (float)sRng.NextDouble() * (b - a); }
		private static float FiniteOr(float value, float fallback)
		{
			return float.IsNaN(value) || float.IsInfinity(value) ? fallback : value;
		}
		private static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

		private static Particle CreateParticle(Registered reg, float x, float y)
		{
			ModParticleEffectDefinition d = reg.Def;
			float angle = Range(d.MinAngleDegrees, d.MaxAngleDegrees) * (float)Math.PI / 180f;
			float speed = Range(d.MinSpeed, d.MaxSpeed);
			float duration = Range(d.MinDurationMs, d.MaxDurationMs) / 1000f;
			float size = Range(d.MinStartSize, d.MaxStartSize);
			return new Particle
			{
				Def = d, X = x, Y = y, VX = (float)Math.Cos(angle) * speed, VY = (float)Math.Sin(angle) * speed,
				Age = 0f, Duration = duration, StartSize = size, EndSize = size * d.EndSizeScale,
				Rotation = Range(0f, 360f), Spin = Range(d.MinSpinDegreesPerSecond, d.MaxSpinDegreesPerSecond)
			};
		}

		private static int FindSlot(Registered reg, float x, float y)
		{
			ModParticleEffectDefinition d = reg.Def;
			bool continuous = d.EmissionRatePerSecond > 0f;
			if (sTotalParticles >= MaxParticlesTotal) return 0;
			// 爆发式特效不是持续发射器：初始粒子全部随时间消亡后，
			// 该实例会在 Advance 中退出。持续发射器会立即开始发射，
			// 直到可选的 EmitDurationMs 耗尽或被停止。
			Instance inst = new Instance { Handle = sNextHandle++, Owner = reg.Owner, Effect = reg, X = x, Y = y, Continuous = continuous, Emitting = continuous };
			sInstances[inst.Handle] = inst;
			if (!continuous) EmitBurst(inst);
			return inst.Handle;
		}

		private static void EmitBurst(Instance inst)
		{
			ModParticleEffectDefinition d = inst.Effect.Def;
			int n = sRng.Next(d.MinParticles, d.MaxParticles + 1);
			for (int i = 0; i < n; i++) AddParticle(inst);
			inst.InitialBurstDone = true;
		}

		private static void AddParticle(Instance inst)
		{
			if (inst.Particles.Count >= MaxParticlesPerInstance || sTotalParticles >= MaxParticlesTotal) return;
			inst.Particles.Add(CreateParticle(inst.Effect, inst.X, inst.Y));
			sTotalParticles++;
		}

		/// <summary>在逻辑屏幕坐标 (x,y) 处启动爆发式特效（速率 0）或持续发射器/拖尾。</summary>
		public static int PlayParticleEffect(string theEffectId, float theX, float theY)
		{
			string key = Key(theEffectId);
			if (key.Length == 0) return 0;
			lock (sLock)
			{
				Registered reg;
				if (!sDefs.TryGetValue(key, out reg) || !reg.Active) return 0;
				return FindSlot(reg, theX, theY);
			}
		}

		public static int StartTrailEffect(string theEffectId, float theX, float theY)
		{
			return PlayParticleEffect(theEffectId, theX, theY);
		}

		/// <summary>将粒子特效实例（例如持续发射的拖尾）移动到新的逻辑位置。</summary>
		public static bool UpdateEffectPosition(int theHandle, float theX, float theY)
		{
			lock (sLock)
			{
				Instance inst;
				if (!sInstances.TryGetValue(theHandle, out inst)) return false;
				inst.X = theX; inst.Y = theY;
				return true;
			}
		}

		public static bool UpdateTrailEffect(int theHandle, float theX, float theY)
		{
			return UpdateEffectPosition(theHandle, theX, theY);
		}

		/// <summary>停止发射，并立即移除该实例的全部存活粒子。</summary>
		public static bool StopEffect(int theHandle)
		{
			lock (sLock)
			{
				Instance inst;
				if (!sInstances.TryGetValue(theHandle, out inst)) return false;
				sTotalParticles -= inst.Particles.Count;
				inst.Particles.Clear();
				inst.Emitting = false;
				sInstances.Remove(theHandle);
				return true;
			}
		}

		public static bool StopTrailEffect(int theHandle) { return StopEffect(theHandle); }

		public static bool IsEffectAlive(int theHandle)
		{
			lock (sLock) return sInstances.ContainsKey(theHandle);
		}

		public static bool DoesEffectExist(string theEffectId) { return GetParticleEffect(theEffectId) != null; }

		internal static void RemoveByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock)
			{
				List<int> handles = new List<int>();
				foreach (KeyValuePair<int, Instance> kv in sInstances)
					if (string.Equals(kv.Value.Owner, ownerId, StringComparison.OrdinalIgnoreCase)) handles.Add(kv.Key);
				for (int i = 0; i < handles.Count; i++) StopEffect(handles[i]);
				List<string> defKeys = new List<string>();
				foreach (KeyValuePair<string, Registered> kv in sDefs)
					if (string.Equals(kv.Value.Owner, ownerId, StringComparison.OrdinalIgnoreCase)) defKeys.Add(kv.Key);
				for (int i = 0; i < defKeys.Count; i++)
				{
					sDefs[defKeys[i]].Active = false;
					sDefs.Remove(defKeys[i]);
				}
			}
		}

		internal static void ClearAll()
		{
			lock (sLock)
			{
				sInstances.Clear();
				sDefs.Clear();
				sTotalParticles = 0;
				sNextHandle = 1;
			}
		}

		// 在单个 UIDraw 帧内推进模拟（对步长设上限，避免卡顿后出现不稳定）。
		internal static void Advance(float theDeltaSeconds)
		{
			float dt = theDeltaSeconds;
			if (dt < 0f) dt = 0f;
			if (dt > 0.1f) dt = 0.1f;
			lock (sLock)
			{
					List<int> dead = null;
					foreach (KeyValuePair<int, Instance> kv in sInstances)
					{
						Instance inst = kv.Value;
						ModParticleEffectDefinition d = inst.Effect.Def;
						// 定义被替换/注销后立即停止旧实例继续发射；已经存在的粒子仍按原参数自然衰减收尾后回池。
						if (d == null || inst.Effect == null || !inst.Effect.Active) { inst.Emitting = false; inst.Continuous = false; }
						inst.Age += dt;
						if (inst.Continuous && inst.Emitting)
						{
							inst.EmitAge += dt;
							if (d.EmitDurationMs > 0 && inst.EmitAge * 1000f >= d.EmitDurationMs) inst.Emitting = false;
							if (inst.Emitting)
							{
								inst.EmitAccumulator += d.EmissionRatePerSecond * dt;
								int want = (int)inst.EmitAccumulator;
								if (want > 0)
								{
									inst.EmitAccumulator -= want;
									for (int i = 0; i < want; i++) AddParticle(inst);
								}
							}
						}
						float dragFactor = (float)Math.Exp(-Math.Max(0f, d.DragPerSecond) * dt);
						for (int i = inst.Particles.Count - 1; i >= 0; i--)
						{
							Particle p = inst.Particles[i];
							p.Age += dt;
							if (p.Age >= p.Duration)
							{
								inst.Particles.RemoveAt(i);
								sTotalParticles--;
								continue;
							}
							p.VY += d.Gravity * dt;
							p.VX *= dragFactor; p.VY *= dragFactor;
							p.X += p.VX * dt; p.Y += p.VY * dt;
							p.Rotation += p.Spin * dt;
						}
						if (!inst.Emitting && inst.Particles.Count == 0)
						{
							if (dead == null) dead = new List<int>();
							dead.Add(kv.Key);
						}
					}
					if (dead != null) for (int i = 0; i < dead.Count; i++) sInstances.Remove(dead[i]);
			}
		}

		internal static void DrawAll()
		{
			if (sTotalParticles <= 0) return;
			lock (sLock)
			{
				foreach (Instance inst in sInstances.Values)
				{
					ModParticleEffectDefinition d = inst.Effect.Def;
					for (int i = 0; i < inst.Particles.Count; i++)
					{
						Particle p = inst.Particles[i];
						float t = Clamp01(p.Age / Math.Max(0.0001f, p.Duration));
						float size = p.StartSize + (p.EndSize - p.StartSize) * t;
						if (size <= 0.01f) continue;
						Color cs = p.Def.StartColor.Color;
						Color ce = p.Def.EndColor.Color;
						// SexyColor 存储的是预乘 alpha 的 RGB。直接插值这些通道，
						// 即使终点 alpha 为 0，结果依然保持预乘 alpha 的格式。
						byte r = (byte)Math.Max(0, Math.Min(255, cs.R + (ce.R - cs.R) * t));
						byte g = (byte)Math.Max(0, Math.Min(255, cs.G + (ce.G - cs.G) * t));
						byte b = (byte)Math.Max(0, Math.Min(255, cs.B + (ce.B - cs.B) * t));
						byte alpha = (byte)Math.Max(0, Math.Min(255, cs.A + (ce.A - cs.A) * t));
						float rot = (p.Def.MatchVelocityAngle ? (float)Math.Atan2(p.VY, p.VX) : p.Rotation * (float)Math.PI / 180f);
						ModRendering.DrawEffectParticle(p.Def, p.X, p.Y, size, rot, new Color(r, g, b, alpha));
					}
				}
			}
		}
	}
}
