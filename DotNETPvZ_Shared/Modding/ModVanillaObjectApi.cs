using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	/// <summary>
	/// 给原版植物/僵尸/子弹绑定行为对象的注册表。行为沿用新增自定义内容所用的 ModPlantBehaviour /
	/// ModZombieBehaviour / ModProjectileBehaviour 类；只影响注册的原始类型，不改其他类型。
	/// 同一类型多个 MOD 注册时 Priority 大者胜，同优先级后注册者胜；卸载/热重载按 owner 清理。
	/// </summary>
	public static class ModVanillaObjectApi
	{
		private sealed class Entry
		{
			public string OwnerId; public int Priority; public long Order; public object Behaviour;
		}
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sPlants = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Entry> sZombies = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, Entry> sProjectiles = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static long sOrder;
		private static readonly ConditionalWeakTable<object, object> sInitialized = new ConditionalWeakTable<object, object>();

		private static string Owner() { return ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id ?? "unknown"; }
		private static string Key(string owner, int rawType) { return owner + "|" + rawType; }

		private static void Put(Dictionary<string, Entry> map, string owner, int rawType, object behaviour, int priority)
		{
			if (behaviour == null) throw new ArgumentNullException("behaviour");
			if (rawType < 0) throw new ArgumentOutOfRangeException("rawType");
			string key = Key(owner, rawType);
			lock (sLock) map[key] = new Entry { OwnerId = owner, Priority = priority, Order = ++sOrder, Behaviour = behaviour };
		}

		public static ModPlantBehaviour RegisterPlantBehaviour(SeedType theSeedType, ModPlantBehaviour theBehaviour, int thePriority = 0)
		{ Put(sPlants, Owner(), (int)theSeedType, theBehaviour, thePriority); return theBehaviour; }
		public static ModPlantBehaviour RegisterPlantBehaviour(int theSeedType, ModPlantBehaviour theBehaviour, int thePriority = 0)
		{ Put(sPlants, Owner(), theSeedType, theBehaviour, thePriority); return theBehaviour; }
		public static ModZombieBehaviour RegisterZombieBehaviour(int theZombieType, ModZombieBehaviour theBehaviour, int thePriority = 0)
		{ Put(sZombies, Owner(), theZombieType, theBehaviour, thePriority); return theBehaviour; }
		public static ModProjectileBehaviour RegisterProjectileBehaviour(int theProjectileType, ModProjectileBehaviour theBehaviour, int thePriority = 0)
		{ Put(sProjectiles, Owner(), theProjectileType, theBehaviour, thePriority); return theBehaviour; }

		public static bool UnregisterPlantBehaviour(int theSeedType) { return Remove(sPlants, Owner(), theSeedType); }
		public static bool UnregisterZombieBehaviour(int theZombieType) { return Remove(sZombies, Owner(), theZombieType); }
		public static bool UnregisterProjectileBehaviour(int theProjectileType) { return Remove(sProjectiles, Owner(), theProjectileType); }
		private static bool Remove(Dictionary<string, Entry> map, string owner, int rawType) { lock (sLock) return map.Remove(Key(owner, rawType)); }

		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int n = 0; lock (sLock)
			{
				foreach (Dictionary<string, Entry> map in new Dictionary<string, Entry>[] { sPlants, sZombies, sProjectiles })
				{
					List<string> keys = new List<string>();
					foreach (KeyValuePair<string, Entry> kv in map) if (string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
					for (int i = 0; i < keys.Count; i++) { map.Remove(keys[i]); n++; }
				}
			}
			return n;
		}

		private static T Resolve<T>(Dictionary<string, Entry> map, int rawType) where T : class => Resolve<T>(map, rawType, out _);
		private static T Resolve<T>(Dictionary<string, Entry> map, int rawType, out long version) where T : class
		{
			Entry best = null; lock (sLock)
			{
				foreach (Entry e in map.Values)
				{
					string key = Key(e.OwnerId, rawType); if (!map.TryGetValue(key, out Entry current) || !ReferenceEquals(current, e)) continue;
					if (best == null || e.Priority > best.Priority || (e.Priority == best.Priority && e.Order > best.Order)) best = e;
				}
			}
			version = best?.Order ?? 0;
			return best != null ? best.Behaviour as T : null;
		}
		internal static ModPlantBehaviour PlantFor(int seedType) { return Resolve<ModPlantBehaviour>(sPlants, seedType); }
		internal static ModZombieBehaviour ZombieFor(int zombieType) { return Resolve<ModZombieBehaviour>(sZombies, zombieType); }
		internal static ModProjectileBehaviour ProjectileFor(int projectileType) { return Resolve<ModProjectileBehaviour>(sProjectiles, projectileType); }
		internal static ModPlantBehaviour PlantFor(int seed, out long version) => Resolve<ModPlantBehaviour>(sPlants, seed, out version);
		internal static ModZombieBehaviour ZombieFor(int type, out long version) => Resolve<ModZombieBehaviour>(sZombies, type, out version);
		internal static void ResetInitialization(object entity) { if (entity != null) lock (sInitialized) sInitialized.Remove(entity); }
		internal static bool MarkInitializedOnce(object entity, long version = 0)
		{
			lock (sInitialized)
			{
				if (sInitialized.TryGetValue(entity, out object previous) && (long)previous == version) return false;
				sInitialized.Remove(entity);
				sInitialized.Add(entity, version);
				return true;
			}
		}

		/// <summary>对象级子弹行忽略：只改这一枚子弹，不改变该 ProjectileType 的其他实例；可在 ProjectileAdded 事件或行为 OnInitialize 中调用。</summary>
		public static void SetIgnoreZombieRow(object theProjectile, bool theIgnore)
		{
			Projectile p = theProjectile as Projectile; if (p == null) throw new ArgumentException("Expected a Lawn.Projectile instance", "theProjectile");
			p.mIgnoreZombieRowCollision = theIgnore;
		}
		public static bool GetIgnoreZombieRow(object theProjectile)
		{
			Projectile p = theProjectile as Projectile; if (p == null) throw new ArgumentException("Expected a Lawn.Projectile instance", "theProjectile");
			return p.mIgnoreZombieRowCollision;
		}
	}
}
