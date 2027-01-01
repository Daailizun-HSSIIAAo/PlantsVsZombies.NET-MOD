// ============================================================================
// 联机框架：每局共享状态容器（每玩家 KV / 实体归属与敌我关系 / 确定性随机）。
// * 全部为纯托管确定性数据结构，规范序列化（排序键）进入快照与状态哈希。
// * 规则由模式决定：宿主只提供容器与归属/关系查询，不内置 PvP/ZvZ 玩法。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	/// <summary>单个参与者的确定性键值状态（经济/卡组/冷却/分数等由模式定义用法）。</summary>
	public sealed class MultiplayerPlayerState
	{
		public string PlayerId { get; private set; }
		internal readonly SortedDictionary<string, long> Numbers = new SortedDictionary<string, long>(StringComparer.Ordinal);
		internal readonly SortedDictionary<string, string> Texts = new SortedDictionary<string, string>(StringComparer.Ordinal);

		internal MultiplayerPlayerState(string thePlayerId) { this.PlayerId = thePlayerId ?? string.Empty; }

		public bool IsEmpty { get { return this.Numbers.Count == 0 && this.Texts.Count == 0; } }

		public long GetLong(string theKey, long theDefault = 0)
		{
			long v;
			return !string.IsNullOrEmpty(theKey) && this.Numbers.TryGetValue(theKey, out v) ? v : theDefault;
		}

		public int GetInt(string theKey, int theDefault = 0)
		{
			long v = this.GetLong(theKey, theDefault);
			if (v > int.MaxValue) return int.MaxValue;
			if (v < int.MinValue) return int.MinValue;
			return (int)v;
		}

		public void SetLong(string theKey, long theValue)
		{
			if (string.IsNullOrEmpty(theKey)) return;
			if (theValue == 0) this.Numbers.Remove(theKey);
			else this.Numbers[theKey] = theValue;
		}

		public void SetInt(string theKey, int theValue) { this.SetLong(theKey, theValue); }

		public long AddLong(string theKey, long theDelta)
		{
			if (string.IsNullOrEmpty(theKey)) return 0;
			long current = this.GetLong(theKey, 0);
			long next;
			try { next = checked(current + theDelta); }
			catch (OverflowException) { next = theDelta > 0 ? long.MaxValue : long.MinValue; }
			this.SetLong(theKey, next);
			return next;
		}

		public int AddInt(string theKey, int theDelta) { return (int)this.AddLong(theKey, theDelta); }

		/// <summary>资源扣减：足够则扣除并返回 true，不足不修改并返回 false。</summary>
		public bool TrySpend(string theKey, long theCost)
		{
			if (string.IsNullOrEmpty(theKey)) return false;
			if (theCost < 0) theCost = 0;
			long current = this.GetLong(theKey, 0);
			if (current < theCost) return false;
			this.SetLong(theKey, current - theCost);
			return true;
		}

		public bool HasKey(string theKey) { return !string.IsNullOrEmpty(theKey) && (this.Numbers.ContainsKey(theKey) || this.Texts.ContainsKey(theKey)); }

		public string GetString(string theKey, string theDefault = null)
		{
			string v;
			return !string.IsNullOrEmpty(theKey) && this.Texts.TryGetValue(theKey, out v) ? v : theDefault;
		}

		public void SetString(string theKey, string theValue)
		{
			if (string.IsNullOrEmpty(theKey)) return;
			if (theValue == null) this.Texts.Remove(theKey);
			else this.Texts[theKey] = theValue;
		}

		public bool Remove(string theKey)
		{
			if (string.IsNullOrEmpty(theKey)) return false;
			bool a = this.Numbers.Remove(theKey);
			bool b = this.Texts.Remove(theKey);
			return a || b;
		}

		public void Clear() { this.Numbers.Clear(); this.Texts.Clear(); }

		public string[] GetKeys()
		{
			SortedSet<string> keys = new SortedSet<string>(this.Numbers.Keys, StringComparer.Ordinal);
			foreach (string k in this.Texts.Keys) keys.Add(k);
			return ToArray(keys);
		}

		private static string[] ToArray(SortedSet<string> theKeys)
		{
			string[] arr = new string[theKeys.Count];
			theKeys.CopyTo(arr);
			return arr;
		}

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["id"] = this.PlayerId ?? string.Empty;
			if (this.Numbers.Count > 0)
			{
				JObject n = new JObject();
				foreach (KeyValuePair<string, long> kv in this.Numbers) n[kv.Key] = kv.Value;
				o["numbers"] = n;
			}
			if (this.Texts.Count > 0)
			{
				JObject t = new JObject();
				foreach (KeyValuePair<string, string> kv in this.Texts) t[kv.Key] = kv.Value;
				o["texts"] = t;
			}
			return o;
		}

		internal static MultiplayerPlayerState FromJObject(JObject theObj)
		{
			if (theObj == null) return null;
			string id = MultiplayerJson.GetString(theObj, "id", string.Empty);
			MultiplayerPlayerState s = new MultiplayerPlayerState(id);
			JObject numbers = MultiplayerJson.GetObject(theObj, "numbers");
			if (numbers != null)
			{
				foreach (JProperty p in numbers.Properties())
				{
					if (p.Value == null || (p.Value.Type != JTokenType.Integer && p.Value.Type != JTokenType.Float)) continue;
					try { s.Numbers[p.Name] = p.Value.Value<long>(); } catch { }
				}
			}
			JObject texts = MultiplayerJson.GetObject(theObj, "texts");
			if (texts != null)
			{
				foreach (JProperty p in texts.Properties())
				{
					if (p.Value == null || p.Value.Type == JTokenType.Null) continue;
					s.Texts[p.Name] = p.Value.Type == JTokenType.String ? (string)p.Value : p.Value.ToString();
				}
			}
			return s;
		}
	}

	/// <summary>会话内全部玩家的键值状态；按 PlayerId 排序序列化。</summary>
	public sealed class MultiplayerPlayerStateStore
	{
		private readonly SortedDictionary<string, MultiplayerPlayerState> mStates = new SortedDictionary<string, MultiplayerPlayerState>(StringComparer.Ordinal);

		public MultiplayerPlayerState Get(string thePlayerId)
		{
			string id = thePlayerId ?? string.Empty;
			MultiplayerPlayerState state;
			if (!this.mStates.TryGetValue(id, out state))
			{
				state = new MultiplayerPlayerState(id);
				this.mStates[id] = state;
			}
			return state;
		}

		public bool TryGet(string thePlayerId, out MultiplayerPlayerState theState)
		{
			theState = null;
			return !string.IsNullOrEmpty(thePlayerId) && this.mStates.TryGetValue(thePlayerId, out theState);
		}

		public string[] PlayerIds
		{
			get
			{
				List<string> ids = new List<string>();
				foreach (KeyValuePair<string, MultiplayerPlayerState> kv in this.mStates)
					if (!kv.Value.IsEmpty) ids.Add(kv.Key);
				return ids.ToArray();
			}
		}

		public bool Remove(string thePlayerId) { return !string.IsNullOrEmpty(thePlayerId) && this.mStates.Remove(thePlayerId); }

		public void Clear() { this.mStates.Clear(); }

		internal JArray ToJArray()
		{
			JArray arr = new JArray();
			foreach (KeyValuePair<string, MultiplayerPlayerState> kv in this.mStates)
			{
				if (kv.Value.IsEmpty) continue;
				arr.Add(kv.Value.ToJObject());
			}
			return arr;
		}

		internal void Apply(JArray theArray)
		{
			this.mStates.Clear();
			if (theArray == null) return;
			for (int i = 0; i < theArray.Count; i++)
			{
				MultiplayerPlayerState s = MultiplayerPlayerState.FromJObject(theArray[i] as JObject);
				if (s != null) this.mStates[s.PlayerId] = s;
			}
		}
	}

	/// <summary>确定性实体（归属/队伍/阵营/坐标/生命/自定义数据）。坐标与生命均为整数，避免浮点跨平台差异。</summary>
	public sealed class MultiplayerEntity
	{
		public int Id;
		public string OwnerId = string.Empty;
		public string Kind = string.Empty;
		public string FactionId = string.Empty;
		public string TeamId = string.Empty;
		public int X;
		public int Y;
		public int Hp;
		public int MaxHp;
		public bool Alive = true;
		/// <summary>模式自定义字符串数据（如卡牌/状态编码），参与快照与哈希。</summary>
		public string Data = string.Empty;

		public bool IsAlive { get { return this.Alive && this.Hp > 0; } }

		public void Move(int theX, int theY) { this.X = theX; this.Y = theY; }

		public int Damage(int theAmount)
		{
			if (theAmount <= 0 || !this.Alive) return 0;
			int applied = Math.Min(this.Hp, theAmount);
			this.Hp -= applied;
			if (this.Hp <= 0) { this.Hp = 0; this.Alive = false; }
			return applied;
		}

		public int Heal(int theAmount)
		{
			if (theAmount <= 0 || !this.Alive) return 0;
			int healed = Math.Min(theAmount, Math.Max(0, this.MaxHp - this.Hp));
			this.Hp += healed;
			return healed;
		}

		public void Kill() { this.Hp = 0; this.Alive = false; }

		internal MultiplayerEntity Clone()
		{
			return new MultiplayerEntity
			{
				Id = this.Id, OwnerId = this.OwnerId, Kind = this.Kind, FactionId = this.FactionId, TeamId = this.TeamId,
				X = this.X, Y = this.Y, Hp = this.Hp, MaxHp = this.MaxHp, Alive = this.Alive, Data = this.Data ?? string.Empty
			};
		}

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["id"] = this.Id;
			o["owner"] = this.OwnerId ?? string.Empty;
			o["kind"] = this.Kind ?? string.Empty;
			o["faction"] = this.FactionId ?? string.Empty;
			o["team"] = this.TeamId ?? string.Empty;
			o["x"] = this.X;
			o["y"] = this.Y;
			o["hp"] = this.Hp;
			o["maxHp"] = this.MaxHp;
			o["alive"] = this.Alive;
			o["data"] = this.Data ?? string.Empty;
			return o;
		}

		internal static MultiplayerEntity FromJObject(JObject theObj)
		{
			if (theObj == null) return null;
			return new MultiplayerEntity
			{
				Id = MultiplayerJson.GetInt(theObj, "id", 0),
				OwnerId = MultiplayerJson.GetString(theObj, "owner", string.Empty),
				Kind = MultiplayerJson.GetString(theObj, "kind", string.Empty),
				FactionId = MultiplayerJson.GetString(theObj, "faction", string.Empty),
				TeamId = MultiplayerJson.GetString(theObj, "team", string.Empty),
				X = MultiplayerJson.GetInt(theObj, "x", 0),
				Y = MultiplayerJson.GetInt(theObj, "y", 0),
				Hp = MultiplayerJson.GetInt(theObj, "hp", 0),
				MaxHp = MultiplayerJson.GetInt(theObj, "maxHp", 0),
				Alive = MultiplayerJson.GetBool(theObj, "alive", false),
				Data = MultiplayerJson.GetString(theObj, "data", string.Empty)
			};
		}
	}

	/// <summary>实体归属与敌我关系容器（框架级 MP-12/13 能力；规则仍由模式定义）。</summary>
	public sealed class MultiplayerEntityStore
	{
		private readonly Func<string, MultiplayerParticipant> mLookupParticipant;
		private readonly List<MultiplayerEntity> mEntities = new List<MultiplayerEntity>();
		private readonly SortedDictionary<string, MultiplayerTeamRelation> mFactionRelations = new SortedDictionary<string, MultiplayerTeamRelation>(StringComparer.Ordinal);
		private readonly SortedDictionary<string, MultiplayerTeamRelation> mTeamRelations = new SortedDictionary<string, MultiplayerTeamRelation>(StringComparer.Ordinal);
		private int mNextId = 1;

		internal MultiplayerEntityStore(Func<string, MultiplayerParticipant> theLookup) { this.mLookupParticipant = theLookup; }

		public int Count { get { return this.mEntities.Count; } }
		public int NextId { get { return this.mNextId; } }

		public MultiplayerEntity[] All()
		{
			return this.mEntities.ToArray();
		}

		public MultiplayerEntity Find(int theId)
		{
			for (int i = 0; i < this.mEntities.Count; i++) if (this.mEntities[i].Id == theId) return this.mEntities[i];
			return null;
		}

		public bool TryGet(int theId, out MultiplayerEntity theEntity)
		{
			theEntity = this.Find(theId);
			return theEntity != null;
		}

		/// <summary>生成实体：归属参与者的队伍/阵营默认继承参与者，可用参数覆盖；同样默认继承者用于环境单位（owner 为空）。</summary>
		public MultiplayerEntity Spawn(string theOwnerId, string theKind, int theX, int theY, int theHp, string theData = null, string theFactionOverride = null, string theTeamOverride = null)
		{
			MultiplayerParticipant owner = !string.IsNullOrEmpty(theOwnerId) && this.mLookupParticipant != null ? this.mLookupParticipant(theOwnerId) : null;
			MultiplayerEntity e = new MultiplayerEntity();
			e.Id = this.mNextId++;
			e.OwnerId = theOwnerId ?? string.Empty;
			e.Kind = theKind ?? string.Empty;
			e.FactionId = theFactionOverride ?? (owner != null ? owner.FactionId ?? string.Empty : string.Empty);
			e.TeamId = theTeamOverride ?? (owner != null ? owner.TeamId ?? string.Empty : string.Empty);
			e.X = theX;
			e.Y = theY;
			e.MaxHp = Math.Max(1, theHp);
			e.Hp = e.MaxHp;
			e.Alive = true;
			e.Data = theData ?? string.Empty;
			this.mEntities.Add(e);
			return e;
		}

		public bool Remove(int theId)
		{
			for (int i = 0; i < this.mEntities.Count; i++)
			{
				if (this.mEntities[i].Id != theId) continue;
				this.mEntities.RemoveAt(i);
				return true;
			}
			return false;
		}

		public int RemoveAll(Func<MultiplayerEntity, bool> thePredicate)
		{
			if (thePredicate == null) return 0;
			int removed = 0;
			for (int i = this.mEntities.Count - 1; i >= 0; i--)
			{
				if (!thePredicate(this.mEntities[i])) continue;
				this.mEntities.RemoveAt(i);
				removed++;
			}
			return removed;
		}

		private static string PairKey(string theA, string theB)
		{
			string a = theA ?? string.Empty;
			string b = theB ?? string.Empty;
			return string.CompareOrdinal(a, b) <= 0 ? a + "\u0001" + b : b + "\u0001" + a;
		}

		/// <summary>设置阵营对关系（对称）。用于同族对抗（如 A 植物 vs B 植物）或同盟覆盖。</summary>
		public void SetFactionRelation(string theFactionA, string theFactionB, MultiplayerTeamRelation theRelation)
		{
			this.mFactionRelations[PairKey(theFactionA, theFactionB)] = theRelation;
		}

		/// <summary>设置队伍对关系（对称）。</summary>
		public void SetTeamRelation(string theTeamA, string theTeamB, MultiplayerTeamRelation theRelation)
		{
			this.mTeamRelations[PairKey(theTeamA, theTeamB)] = theRelation;
		}

		public void ClearCustomRelations()
		{
			this.mFactionRelations.Clear();
			this.mTeamRelations.Clear();
		}

		/// <summary>
		/// 关系判定顺序：阵营对显式覆盖 → 队伍对显式覆盖 → 默认（同队伍=友好；跨队伍=敌对；
		/// 缺少队伍时按同阵营=友好、不同阵营=敌对）。同阵营跨队伍默认敌对，支持“同族对抗”。
		/// </summary>
		public MultiplayerTeamRelation GetRelation(string theFactionA, string theTeamA, string theFactionB, string theTeamB)
		{
			MultiplayerTeamRelation rel;
			if (this.mFactionRelations.TryGetValue(PairKey(theFactionA, theFactionB), out rel)) return rel;
			if (this.mTeamRelations.TryGetValue(PairKey(theTeamA, theTeamB), out rel)) return rel;
			bool hasTeamA = !string.IsNullOrEmpty(theTeamA);
			bool hasTeamB = !string.IsNullOrEmpty(theTeamB);
			if (hasTeamA && hasTeamB) return string.Equals(theTeamA, theTeamB, StringComparison.Ordinal) ? MultiplayerTeamRelation.Friendly : MultiplayerTeamRelation.Hostile;
			bool hasFactionA = !string.IsNullOrEmpty(theFactionA);
			bool hasFactionB = !string.IsNullOrEmpty(theFactionB);
			if (hasFactionA && hasFactionB) return string.Equals(theFactionA, theFactionB, StringComparison.Ordinal) ? MultiplayerTeamRelation.Friendly : MultiplayerTeamRelation.Hostile;
			return MultiplayerTeamRelation.Neutral;
		}

		public MultiplayerTeamRelation GetRelation(MultiplayerParticipant theA, MultiplayerParticipant theB)
		{
			if (theA == null || theB == null) return MultiplayerTeamRelation.Neutral;
			return this.GetRelation(theA.FactionId, theA.TeamId, theB.FactionId, theB.TeamId);
		}

		public MultiplayerTeamRelation GetRelation(MultiplayerEntity theA, MultiplayerEntity theB)
		{
			if (theA == null || theB == null) return MultiplayerTeamRelation.Neutral;
			return this.GetRelation(theA.FactionId, theA.TeamId, theB.FactionId, theB.TeamId);
		}

		public bool AreEnemies(string theFactionA, string theTeamA, string theFactionB, string theTeamB)
		{
			return this.GetRelation(theFactionA, theTeamA, theFactionB, theTeamB) == MultiplayerTeamRelation.Hostile;
		}

		public bool AreEnemies(MultiplayerEntity theA, MultiplayerEntity theB)
		{
			if (theA == null || theB == null || theA.Id == theB.Id) return false;
			return this.AreEnemies(theA.FactionId, theA.TeamId, theB.FactionId, theB.TeamId);
		}

		/// <summary>目标选择判定：攻击者与目标均存活、非同一实体、阵营/队伍关系为敌对。</summary>
		public bool CanTarget(int theAttackerId, int theTargetId)
		{
			if (theAttackerId == theTargetId) return false;
			MultiplayerEntity attacker = this.Find(theAttackerId);
			MultiplayerEntity target = this.Find(theTargetId);
			if (attacker == null || target == null || !attacker.IsAlive || !target.IsAlive) return false;
			return this.AreEnemies(attacker, target);
		}

		internal void Reset()
		{
			this.mEntities.Clear();
			this.mFactionRelations.Clear();
			this.mTeamRelations.Clear();
			this.mNextId = 1;
		}

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["nextId"] = this.mNextId;
			JArray ents = new JArray();
			for (int i = 0; i < this.mEntities.Count; i++) ents.Add(this.mEntities[i].ToJObject());
			o["entities"] = ents;
			o["factionRelations"] = RelationsToJArray(this.mFactionRelations);
			o["teamRelations"] = RelationsToJArray(this.mTeamRelations);
			return o;
		}

		private static JArray RelationsToJArray(SortedDictionary<string, MultiplayerTeamRelation> theMap)
		{
			JArray arr = new JArray();
			foreach (KeyValuePair<string, MultiplayerTeamRelation> kv in theMap)
			{
				string[] parts = kv.Key.Split('\u0001');
				JObject item = new JObject();
				item["a"] = parts.Length > 0 ? parts[0] : string.Empty;
				item["b"] = parts.Length > 1 ? parts[1] : string.Empty;
				item["relation"] = (int)kv.Value;
				arr.Add(item);
			}
			return arr;
		}

		private static void RelationsFromJArray(JArray theArray, SortedDictionary<string, MultiplayerTeamRelation> theMap)
		{
			theMap.Clear();
			if (theArray == null) return;
			for (int i = 0; i < theArray.Count; i++)
			{
				JObject item = theArray[i] as JObject;
				if (item == null) continue;
				string a = MultiplayerJson.GetString(item, "a", string.Empty);
				string b = MultiplayerJson.GetString(item, "b", string.Empty);
				int rel = MultiplayerJson.GetInt(item, "relation", 0);
				if (rel < 0 || rel > 2) continue;
				theMap[PairKey(a, b)] = (MultiplayerTeamRelation)rel;
			}
		}

		internal void Apply(JObject theObj)
		{
			this.Reset();
			if (theObj == null) return;
			this.mNextId = Math.Max(1, MultiplayerJson.GetInt(theObj, "nextId", 1));
			JArray ents = MultiplayerJson.GetArray(theObj, "entities");
			if (ents != null)
			{
				for (int i = 0; i < ents.Count; i++)
				{
					MultiplayerEntity e = MultiplayerEntity.FromJObject(ents[i] as JObject);
					if (e != null) this.mEntities.Add(e);
				}
			}
			this.mEntities.Sort(delegate(MultiplayerEntity a, MultiplayerEntity b) { return a.Id.CompareTo(b.Id); });
			for (int i = 0; i < this.mEntities.Count; i++)
				if (this.mEntities[i].Id >= this.mNextId) this.mNextId = this.mEntities[i].Id + 1;
			RelationsFromJArray(MultiplayerJson.GetArray(theObj, "factionRelations"), this.mFactionRelations);
			RelationsFromJArray(MultiplayerJson.GetArray(theObj, "teamRelations"), this.mTeamRelations);
		}

		internal string ToCanonicalString()
		{
			return MultiplayerJson.Serialize(this.ToJObject());
		}
	}

	/// <summary>会话级确定性随机（SplitMix64）；状态随快照保存/恢复并参与状态哈希。</summary>
	public sealed class MultiplayerRng
	{
		private ulong mState;

		public MultiplayerRng(long theSeed) { this.Reseed(theSeed); }

		public void Reseed(long theSeed)
		{
			// 先用 SplitMix 混合种子，避免连续小种子产生相关序列
			this.mState = (ulong)theSeed ^ 0x9E3779B97F4A7C15UL;
			this.mState = Mix(this.mState);
		}

		private static ulong Mix(ulong z)
		{
			z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
			z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
			return z ^ (z >> 31);
		}

		public ulong State { get { return this.mState; } }

		internal string GetStateHex() { return "s1:" + this.mState.ToString("x16", CultureInfo.InvariantCulture); }

		internal bool RestoreStateHex(string theHex)
		{
			if (string.IsNullOrEmpty(theHex) || !theHex.StartsWith("s1:", StringComparison.Ordinal)) return false;
			ulong v;
			if (!ulong.TryParse(theHex.Substring(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
			this.mState = v;
			return true;
		}

		public ulong NextUInt64()
		{
			unchecked
			{
				this.mState += 0x9E3779B97F4A7C15UL;
				return Mix(this.mState);
			}
		}

		public int NextInt(int theMaxExclusive)
		{
			if (theMaxExclusive <= 0) return 0;
			if (theMaxExclusive == 1) return 0;
			ulong bound = (ulong)theMaxExclusive;
			ulong limit = ulong.MaxValue - (ulong.MaxValue % bound);
			ulong v;
			do { v = this.NextUInt64() >> 1; } while (v >= limit);
			return (int)(v % bound);
		}

		public int NextInt(int theMinInclusive, int theMaxExclusive)
		{
			if (theMaxExclusive <= theMinInclusive) return theMinInclusive;
			long width = (long)theMaxExclusive - (long)theMinInclusive;
			if (width <= int.MaxValue) return theMinInclusive + this.NextInt((int)width);
			return (int)(theMinInclusive + (long)(this.NextUInt64() % (ulong)width));
		}

		public float NextFloat()
		{
			// 24 位尾数，结果严格位于 [0,1)
			return (float)((this.NextUInt64() >> 40) * (1.0 / 16777216.0));
		}

		public bool NextBool() { return (this.NextUInt64() & 1UL) != 0; }

		public bool Chance(float theProbability)
		{
			if (theProbability <= 0f) return false;
			if (theProbability >= 1f) return true;
			return this.NextFloat() < theProbability;
		}

		public void Shuffle<T>(IList<T> theList)
		{
			if (theList == null || theList.Count < 2) return;
			for (int i = theList.Count - 1; i > 0; i--)
			{
				int j = this.NextInt(i + 1);
				T tmp = theList[i];
				theList[i] = theList[j];
				theList[j] = tmp;
			}
		}
	}

	/// <summary>一局共享状态：玩家 KV + 实体/关系 + 随机源。</summary>
	public sealed class MultiplayerMatchState
	{
		public MultiplayerPlayerStateStore Players { get; private set; }
		public MultiplayerEntityStore Entities { get; private set; }
		public MultiplayerRng Rng { get; private set; }

		internal MultiplayerMatchState(Func<string, MultiplayerParticipant> theLookup)
		{
			this.Players = new MultiplayerPlayerStateStore();
			this.Entities = new MultiplayerEntityStore(theLookup);
			this.Rng = new MultiplayerRng(0);
		}

		internal void Reset(long theSeed)
		{
			this.Players.Clear();
			this.Entities.Reset();
			this.Rng = new MultiplayerRng(theSeed);
		}

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["players"] = this.Players.ToJArray();
			o["entities"] = this.Entities.ToJObject();
			o["rng"] = this.Rng.GetStateHex();
			return o;
		}

		internal bool Apply(JObject theObj, out string theError)
		{
			theError = null;
			if (theObj == null) { theError = "match_state_missing"; return false; }
			string rng = MultiplayerJson.GetString(theObj, "rng", null);
			if (string.IsNullOrEmpty(rng) || !this.Rng.RestoreStateHex(rng)) { theError = "rng_state_invalid"; return false; }
			this.Players.Apply(MultiplayerJson.GetArray(theObj, "players"));
			this.Entities.Apply(MultiplayerJson.GetObject(theObj, "entities"));
			return true;
		}

		internal string CanonicalString()
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("players=").Append(MultiplayerJson.Serialize(this.Players.ToJArray()));
			sb.Append(";entities=").Append(this.Entities.ToCanonicalString());
			sb.Append(";rng=").Append(this.Rng.GetStateHex());
			return sb.ToString();
		}
	}
}
