using System;
using System.Collections.Generic;
using System.Reflection;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>场上防具实例的只读快照。</summary>
	public sealed class ModArmorInfo
	{
		public string ArmorId;
		public string Name;
		public ModArmorSlot Slot;
		public int Health;
		public int MaxHealth;
		public int StateIndex;
		public bool Stealable;
	}

	public class ModArmorEventArgs : EventArgs
	{
		public object Zombie;
		public string ArmorId;
		public ModArmorSlot Slot;
		public int HealthBefore;
		public int HealthAfter;
	}

	public sealed class ModArmorDamageEventArgs : ModArmorEventArgs
	{
		public int Absorbed;
		public int Overflow;
		public uint DamageFlags;
	}

	public sealed class ModArmorStateEventArgs : ModArmorEventArgs
	{
		public int OldState;
		public int NewState;
	}

	public sealed class ModArmorBrokenEventArgs : ModArmorEventArgs
	{
		public ModArmorRemoveReason Reason;
	}

	/// <summary>防具事件。每个订阅者单独隔离异常；热重载时按旧程序集退订。</summary>
	public static class ModArmorEvents
	{
		private static readonly ModOwnedEvent<Action<ModArmorEventArgs>> sEquipped = new ModOwnedEvent<Action<ModArmorEventArgs>>();
		private static readonly ModOwnedEvent<Action<ModArmorDamageEventArgs>> sAbsorbed = new ModOwnedEvent<Action<ModArmorDamageEventArgs>>();
		private static readonly ModOwnedEvent<Action<ModArmorStateEventArgs>> sStateChanged = new ModOwnedEvent<Action<ModArmorStateEventArgs>>();
		private static readonly ModOwnedEvent<Action<ModArmorBrokenEventArgs>> sBroken = new ModOwnedEvent<Action<ModArmorBrokenEventArgs>>();
		public static event Action<ModArmorEventArgs> ArmorEquipped
		{
			add { sEquipped.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sEquipped.Remove(value); }
		}
		public static event Action<ModArmorDamageEventArgs> ArmorAbsorbed
		{
			add { sAbsorbed.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sAbsorbed.Remove(value); }
		}
		public static event Action<ModArmorStateEventArgs> ArmorStateChanged
		{
			add { sStateChanged.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sStateChanged.Remove(value); }
		}
		public static event Action<ModArmorBrokenEventArgs> ArmorBroken
		{
			add { sBroken.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sBroken.Remove(value); }
		}

		private static void SafeInvoke<T>(ModOwnedEvent<Action<T>> theSlot, T theArgs) where T : EventArgs
		{
			KeyValuePair<Action<T>, string>[] list = theSlot.SnapshotOwned();
			for (int i = 0; i < list.Length; i++)
			{
				try
				{
					Action<T> handler = list[i].Key;
					if (handler == null) continue;
					string owner = list[i].Value;
					if (string.IsNullOrEmpty(owner) || string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						Type declaring = handler.Method != null ? handler.Method.DeclaringType : null;
						if (declaring != null) foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates()) if (st != null && st.Assembly == declaring.Assembly && st.Info != null) { owner = st.Info.Id; break; }
					}
					if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					{
						using (ModContext.Activate(new ModOwner(owner, owner, null))) handler(theArgs);
					}
					else handler(theArgs);
				}
				catch (Exception ex)
				{
					ModDiagnostics.Log("Armor", "event handler failed: " + ex.GetType().Name + ": " + ex.Message);
				}
			}
		}

		internal static void RaiseEquipped(ModArmorEventArgs theArgs) { SafeInvoke(sEquipped, theArgs); }
		internal static void RaiseAbsorbed(ModArmorDamageEventArgs theArgs) { SafeInvoke(sAbsorbed, theArgs); }
		internal static void RaiseStateChanged(ModArmorStateEventArgs theArgs) { SafeInvoke(sStateChanged, theArgs); }
		internal static void RaiseBroken(ModArmorBrokenEventArgs theArgs) { SafeInvoke(sBroken, theArgs); }

		internal static void RemoveHandlersFromAssembly(Assembly theAssembly)
		{
			if (theAssembly == null) return;
			sEquipped.RemoveByAssembly(theAssembly);
			sAbsorbed.RemoveByAssembly(theAssembly);
			sStateChanged.RemoveByAssembly(theAssembly);
			sBroken.RemoveByAssembly(theAssembly);
		}

		internal static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			return sEquipped.RemoveByOwner(theOwnerId) + sAbsorbed.RemoveByOwner(theOwnerId) + sStateChanged.RemoveByOwner(theOwnerId) + sBroken.RemoveByOwner(theOwnerId);
		}
	}

	/// <summary>僵尸身上的防具运行时实例；由 Zombie.mModArmorHead / mModArmorHand 持有。</summary>
	internal sealed class ModArmorRuntime
	{
		internal ModArmorDefinition Definition;
		internal string ArmorId;
		internal Zombie Owner;
		internal ModArmorSlot Slot;
		internal int Health;
		internal int MaxHealth;
		internal int StateIndex;
		internal Image AppliedImage;
		internal string AppliedImageId;
	}

	/// <summary>防具运行时 API：装配、查询、改血、移除、偷取、伤害分池与存档接缝。</summary>
	public static class ModArmorApi
	{
		private static readonly object sInstancesLock = new object();
		// 弱引用使定义在热重载后仍能重新绑定到存活实例，同时不会永久强引用已被废弃的僵尸
		// （及其整个棋盘），避免关卡被丢弃后这些对象仍无法回收。
		private static readonly List<WeakReference<ModArmorRuntime>> sInstances = new List<WeakReference<ModArmorRuntime>>();
		private const uint DAMAGE_FLAG_BYPASSES_SHIELD = 1u;
		private const uint DAMAGE_FLAG_DOESNT_LEAVE_BODY = 16u;

		private static void Log(string theMessage)
		{
			ModDiagnostics.Log("Armor", theMessage);
		}

		private static void LogFailure(string theOperation, string theArmorId, Zombie theZombie, ModArmorSlot theSlot, string theReason)
		{
			Log(theOperation + " armor='" + (theArmorId ?? string.Empty) + "' zombie=" + (theZombie == null ? "null" : theZombie.GetType().Name) + " slot=" + theSlot + " reason=" + theReason);
		}

		private static void LogException(string theOperation, Exception theException)
		{
			Log(theOperation + " failed: " + theException.GetType().Name + ": " + theException.Message);
		}

		private static bool IsValidSlot(ModArmorSlot theSlot)
		{
			return theSlot == ModArmorSlot.Head || theSlot == ModArmorSlot.Hand;
		}

		private static ModArmorRuntime GetSlot(Zombie theZombie, ModArmorSlot theSlot)
		{
			if (theZombie == null) return null;
			return theSlot == ModArmorSlot.Head ? theZombie.mModArmorHead : (theSlot == ModArmorSlot.Hand ? theZombie.mModArmorHand : null);
		}

		private static void SetSlot(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			if (theZombie == null) return;
			if (theSlot == ModArmorSlot.Head) theZombie.mModArmorHead = theInstance;
			else if (theSlot == ModArmorSlot.Hand) theZombie.mModArmorHand = theInstance;
		}

		private static bool TryResolveLive(object theZombie, string theOperation, string theArmorId, ModArmorSlot theSlot, out Zombie theResolved)
		{
			theResolved = theZombie as Zombie;
			if (theResolved == null)
			{
				LogFailure(theOperation, theArmorId, null, theSlot, "not-a-zombie");
				return false;
			}
			if (theResolved.mDead || theResolved.IsDeadOrDying())
			{
				LogFailure(theOperation, theArmorId, theResolved, theSlot, "dead-zombie");
				return false;
			}
			if (!IsValidSlot(theSlot))
			{
				LogFailure(theOperation, theArmorId, theResolved, theSlot, "invalid-slot");
				return false;
			}
			return true;
		}

		internal static int CalculateStateIndex(ModArmorDefinition theDefinition, int theHealth, int theMaxHealth)
		{
			if (theDefinition == null || theDefinition.States == null || theDefinition.States.Count <= 1 || theMaxHealth <= 0) return 0;
			int index = 0;
			for (int i = 1; i < theDefinition.States.Count; i++)
			{
				ModArmorState state = theDefinition.States[i];
				if (state != null && (double)theHealth < (double)state.ThresholdFraction * (double)theMaxHealth) index = i;
				else break;
			}
			return index;
		}

		private static string GetArmorId(ModArmorRuntime theInstance)
		{
			if (theInstance == null) return string.Empty;
			if (!string.IsNullOrEmpty(theInstance.ArmorId)) return theInstance.ArmorId;
			return theInstance.Definition != null ? theInstance.Definition.NamespacedId : string.Empty;
		}

		private static void TrackInstance(ModArmorRuntime theInstance)
		{
			if (theInstance == null) return;
			lock (sInstancesLock)
			{
				for (int i = sInstances.Count - 1; i >= 0; i--)
				{
					ModArmorRuntime existing;
					if (!sInstances[i].TryGetTarget(out existing)) { sInstances.RemoveAt(i); continue; }
					if (ReferenceEquals(existing, theInstance)) return;
				}
				sInstances.Add(new WeakReference<ModArmorRuntime>(theInstance));
			}
		}

		private static void UntrackInstance(ModArmorRuntime theInstance)
		{
			if (theInstance == null) return;
			lock (sInstancesLock)
			{
				for (int i = sInstances.Count - 1; i >= 0; i--)
				{
					ModArmorRuntime existing;
					if (!sInstances[i].TryGetTarget(out existing)) { sInstances.RemoveAt(i); continue; }
					if (ReferenceEquals(existing, theInstance)) sInstances.RemoveAt(i);
				}
			}
		}

		private static ModArmorInfo BuildInfo(ModArmorRuntime theInstance, ModArmorSlot theSlot)
		{
			if (theInstance == null) return null;
			ModArmorDefinition def = theInstance.Definition;
			return new ModArmorInfo
			{
				ArmorId = GetArmorId(theInstance),
				Name = def != null ? def.Name : GetArmorId(theInstance),
				Slot = def != null ? def.Slot : theSlot,
				Health = theInstance.Health,
				MaxHealth = theInstance.MaxHealth,
				StateIndex = theInstance.StateIndex,
				Stealable = def != null && def.Stealable
			};
		}

		private static ModArmorContext BuildContext(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			return new ModArmorContext
			{
				Zombie = theZombie,
				ArmorId = GetArmorId(theInstance),
				Slot = theSlot,
				Health = theInstance.Health,
				MaxHealth = theInstance.MaxHealth,
				StateIndex = theInstance.StateIndex
			};
		}

		private static ModArmorEventArgs BuildEventArgs(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance, int theHealthBefore, int theHealthAfter)
		{
			return new ModArmorEventArgs
			{
				Zombie = theZombie,
				ArmorId = GetArmorId(theInstance),
				Slot = theSlot,
				HealthBefore = theHealthBefore,
				HealthAfter = theHealthAfter
			};
		}

		private static Reanimation GetBodyReanimation(Zombie theZombie)
		{
			try
			{
				if (theZombie == null || theZombie.mApp == null) return null;
				return theZombie.mApp.ReanimationTryToGet(theZombie.mBodyReanimID);
			}
			catch { return null; }
		}

		private static bool TrackExistsIgnoreCase(Reanimation theReanimation, string theTrackName)
		{
			if (theReanimation == null || string.IsNullOrWhiteSpace(theTrackName)) return false;
			try { return theReanimation.TrackExists(theTrackName.Trim()); }
			catch { return false; }
		}

		private static bool ApplyGroupToPrefix(Reanimation theReanimation, string thePrefix, int theGroup)
		{
			if (theReanimation == null || string.IsNullOrWhiteSpace(thePrefix)) return false;
			string prefix = thePrefix.Trim();
			bool matched = false;
			try
			{
				if (theReanimation.mDefinition != null && theReanimation.mDefinition.mTracks != null)
				{
					for (int i = 0; i < theReanimation.mDefinition.mTracks.Length; i++)
					{
						string name = theReanimation.mDefinition.mTracks[i] != null ? theReanimation.mDefinition.mTracks[i].mName : null;
						if (name != null && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { matched = true; break; }
					}
				}
				if (matched) theReanimation.AssignRenderGroupToPrefix(prefix, theGroup);
			}
			catch { return false; }
			return matched;
		}

		private static void ReleaseAppliedImage(ModArmorRuntime theInstance)
		{
			if (theInstance == null) return;
			Image old = theInstance.AppliedImage;
			theInstance.AppliedImage = null;
			theInstance.AppliedImageId = null;
			if (old != null)
			{
				try { ModArtRegistry.ReleaseParticleImage(old); } catch { }
			}
		}

		private static void ApplyStateImage(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			ModArmorDefinition def = theInstance.Definition;
			ModArmorVisual visual = def != null ? def.Visual : null;
			if (visual == null || string.IsNullOrWhiteSpace(visual.TrackName)) return;
			string track = visual.TrackName.Trim();
			Reanimation reanim = GetBodyReanimation(theZombie);
			if (!TrackExistsIgnoreCase(reanim, track))
			{
				LogFailure("visual", def.NamespacedId, theZombie, theSlot, "track-missing:" + track);
				return;
			}
			string imageId = null;
			if (def.States != null && def.States.Count > 0)
			{
				int index = Math.Min(Math.Max(0, theInstance.StateIndex), def.States.Count - 1);
				ModArmorState state = def.States[index];
				if (state != null) imageId = state.ImageId;
			}
			if (string.IsNullOrWhiteSpace(imageId))
			{
				if (theInstance.AppliedImage != null) reanim.SetImageOverride(track, null);
				ReleaseAppliedImage(theInstance);
				return;
			}
			if (theInstance.AppliedImage != null && string.Equals(theInstance.AppliedImageId, imageId, StringComparison.OrdinalIgnoreCase)) return;
			Image image = ModArtRegistry.AcquireImageForOwner(imageId, def.OwnerId);
			if (image == null)
			{
				LogFailure("visual", def.NamespacedId, theZombie, theSlot, "art-unresolved:" + imageId);
				return;
			}
			Image previous = theInstance.AppliedImage;
			reanim.SetImageOverride(track, image);
			theInstance.AppliedImage = image;
			theInstance.AppliedImageId = imageId;
			if (previous != null)
			{
				try { ModArtRegistry.ReleaseParticleImage(previous); } catch { }
			}
		}

		private static void ApplyEquipVisual(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			ModArmorDefinition def = theInstance.Definition;
			ModArmorVisual visual = def != null ? def.Visual : null;
			if (visual == null) return;
			Reanimation reanim = GetBodyReanimation(theZombie);
			if (reanim == null)
			{
				LogFailure("visual", def.NamespacedId, theZombie, theSlot, "no-reanimation");
				return;
			}
			int group = visual.RenderGroup ?? 0;
			if (!string.IsNullOrWhiteSpace(visual.TrackName))
			{
				string track = visual.TrackName.Trim();
				if (TrackExistsIgnoreCase(reanim, track)) reanim.AssignRenderGroupToTrack(track, group);
				else LogFailure("visual", def.NamespacedId, theZombie, theSlot, "track-missing:" + track);
			}
			if (!string.IsNullOrWhiteSpace(visual.TrackPrefix))
			{
				string prefix = visual.TrackPrefix.Trim();
				if (!ApplyGroupToPrefix(reanim, prefix, group)) LogFailure("visual", def.NamespacedId, theZombie, theSlot, "track-prefix-missing:" + prefix);
			}
			if (visual.HideUnderlyingOnEquip)
			{
				string underlying = (visual.UnderlyingTrackName ?? string.Empty).Trim();
				if (underlying.Length == 0)
					LogFailure("visual", def.NamespacedId, theZombie, theSlot, "underlying-track-missing");
				else if (TrackExistsIgnoreCase(reanim, underlying)) reanim.AssignRenderGroupToTrack(underlying, -1);
				else LogFailure("visual", def.NamespacedId, theZombie, theSlot, "underlying-track-missing:" + underlying);
			}
			ApplyStateImage(theZombie, theSlot, theInstance);
		}

		private static void ClearArmorVisual(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			try
			{
				ModArmorDefinition def = theInstance != null ? theInstance.Definition : null;
				ModArmorVisual visual = def != null ? def.Visual : null;
				Reanimation reanim = GetBodyReanimation(theZombie);
				if (reanim != null && visual != null)
				{
					if (!string.IsNullOrWhiteSpace(visual.TrackName))
					{
						string track = visual.TrackName.Trim();
						if (TrackExistsIgnoreCase(reanim, track))
						{
							try
							{
								Image current = reanim.GetImageOverride(track);
								if (theInstance.AppliedImage != null && ReferenceEquals(current, theInstance.AppliedImage))
									reanim.SetImageOverride(track, null);
							}
							catch { }
							reanim.AssignRenderGroupToTrack(track, -1);
						}
					}
					if (!string.IsNullOrWhiteSpace(visual.TrackPrefix))
						ApplyGroupToPrefix(reanim, visual.TrackPrefix.Trim(), -1);
					if (!string.IsNullOrWhiteSpace(visual.UnderlyingTrackName))
					{
						string underlying = visual.UnderlyingTrackName.Trim();
						if (TrackExistsIgnoreCase(reanim, underlying)) reanim.AssignRenderGroupToTrack(underlying, 0);
					}
				}
			}
			catch (Exception ex) { LogException("visual-cleanup", ex); }
			ReleaseAppliedImage(theInstance);
		}

		private static void TryBehaviourOnEquip(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			ModArmorDefinition def = theInstance.Definition;
			if (def == null || !def.IsActive || def.Behaviour == null) return;
			try { def.Behaviour.OnEquip(BuildContext(theZombie, theSlot, theInstance)); }
			catch (Exception ex) { LogException("OnEquip", ex); }
		}

		private static void TryBehaviourOnStateChange(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance, int theOldState, int theNewState)
		{
			ModArmorDefinition def = theInstance.Definition;
			if (def == null || !def.IsActive || def.Behaviour == null) return;
			try { def.Behaviour.OnStateChange(BuildContext(theZombie, theSlot, theInstance), theOldState, theNewState); }
			catch (Exception ex) { LogException("OnStateChange", ex); }
		}

		private static void TryBehaviourOnSteal(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance, ModArmorContext theCtx)
		{
			ModArmorDefinition def = theInstance.Definition;
			if (def == null || !def.IsActive || def.Behaviour == null) return;
			try { def.Behaviour.OnSteal(theCtx); }
			catch (Exception ex) { LogException("OnSteal", ex); }
		}

		private static void TryBehaviourOnBreak(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance, ModArmorContext theCtx, ModArmorRemoveReason theReason)
		{
			ModArmorDefinition def = theInstance.Definition;
			if (def == null || !def.IsActive || def.Behaviour == null) return;
			try { def.Behaviour.OnBreak(theCtx, theReason); }
			catch (Exception ex) { LogException("OnBreak", ex); }
		}

		private static bool AdvanceState(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			ModArmorDefinition def = theInstance.Definition;
			int oldState = theInstance.StateIndex;
			int newState = CalculateStateIndex(def, theInstance.Health, theInstance.MaxHealth);
			if (newState == oldState) return false;
			theInstance.StateIndex = newState;
			bool active = def != null && def.IsActive;
			if (active) ApplyStateImage(theZombie, theSlot, theInstance);
			ModArmorContext ctx = BuildContext(theZombie, theSlot, theInstance);
			if (active) TryBehaviourOnStateChange(theZombie, theSlot, theInstance, oldState, newState);
			ModArmorEvents.RaiseStateChanged(new ModArmorStateEventArgs
			{
				Zombie = theZombie,
				ArmorId = ctx.ArmorId,
				Slot = theSlot,
				HealthBefore = theInstance.Health,
				HealthAfter = theInstance.Health,
				OldState = oldState,
				NewState = newState
			});
			return true;
		}

		private static void SpawnBreakEffects(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance)
		{
			ModArmorDefinition def = theInstance.Definition;
			if (def == null) return;
			if (!string.IsNullOrWhiteSpace(def.BreakParticleId))
			{
				try
				{
					float x = theZombie.mPosX;
					float y = theZombie.mPosY;
					string track = def.Visual != null ? def.Visual.TrackName : null;
					if (!string.IsNullOrWhiteSpace(track))
					{
						// GetTrackPosition 会无条件解引用 mApp。通过定义/API 装配的防具
						// 或无头自测僵尸可能没有存活的动画重放对象；此时将生成点保持在
						// 僵尸中心，而不是让破损粒子因外层 catch 而丢失。
						try
						{
							Reanimation reanimation = theZombie.mApp != null ? theZombie.mApp.ReanimationTryToGet(theZombie.mBodyReanimID) : null;
							// FindTrackIndex 对缺失的轨道返回 0，因此不能用来判断轨道是否存在。
							// TrackExists 不区分大小写；随后调用的 GetTrackPosition
							// 会自行按小写轨道名查找。
							if (reanimation != null && reanimation.TrackExists(track))
								theZombie.GetTrackPosition(ref track, ref x, ref y);
							else
								LogFailure("break-particle-position", def.NamespacedId, theZombie, theSlot, "track-unavailable-using-zombie-center:" + track);
						}
						catch (Exception ex)
						{
							x = theZombie.mPosX;
							y = theZombie.mPosY;
							LogException("break-particle-position", ex);
						}
					}
					int handle = ModParticleApi.SpawnParticle(def.BreakParticleId, (int)x, (int)y, 0);
					if (handle <= 0) LogFailure("break-particle", def.NamespacedId, theZombie, theSlot, "particle-not-found:" + def.BreakParticleId);
				}
				catch (Exception ex) { LogException("break-particle", ex); }
			}
			if (!string.IsNullOrWhiteSpace(def.BreakSoundId))
			{
				try { ModAudioApi.Play(def.BreakSoundId); }
				catch (Exception ex) { LogException("break-sound", ex); }
			}
		}

		// 在触发回调前先将确切实例从槽位移除。这样可重入的
		// OnBreak/OnSteal 处理器便能装备替换防具，而不会在之后被误删。
		private static bool RemoveInternal(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance, ModArmorRemoveReason theReason, uint theFlags)
		{
			if (theZombie == null || theInstance == null || !IsValidSlot(theSlot)) return false;
			if (!ReferenceEquals(GetSlot(theZombie, theSlot), theInstance)) return false;
			SetSlot(theZombie, theSlot, null);
			UntrackInstance(theInstance);
			ModArmorDefinition def = theInstance.Definition;
			string armorId = GetArmorId(theInstance);
			ClearArmorVisual(theZombie, theSlot, theInstance);
			if (theReason != ModArmorRemoveReason.Replaced && theReason != ModArmorRemoveReason.Killed && (theFlags & DAMAGE_FLAG_DOESNT_LEAVE_BODY) == 0)
				SpawnBreakEffects(theZombie, theSlot, theInstance);
			ModArmorContext ctx = BuildContext(theZombie, theSlot, theInstance);
			bool active = def != null && def.IsActive;
			if (active && theReason == ModArmorRemoveReason.Stolen)
				TryBehaviourOnSteal(theZombie, theSlot, theInstance, ctx);
			if (active) TryBehaviourOnBreak(theZombie, theSlot, theInstance, ctx, theReason);
			ModArmorEvents.RaiseBroken(new ModArmorBrokenEventArgs
			{
				Zombie = theZombie,
				ArmorId = armorId,
				Slot = theSlot,
				HealthBefore = theInstance.Health,
				HealthAfter = theInstance.Health,
				Reason = theReason
			});
			return true;
		}

		private static bool EquipResolved(object theZombieObject, ModArmorSlot theSlot, ModArmorDefinition theDefinition)
		{
			Zombie zombie = theZombieObject as Zombie;
			string armorId = theDefinition != null ? theDefinition.NamespacedId : string.Empty;
			if (!TryResolveLive(theZombieObject, "equip", armorId, theSlot, out zombie)) return false;
			if (theDefinition == null || !theDefinition.IsActive)
			{
				LogFailure("equip", armorId, zombie, theSlot, "unregistered");
				return false;
			}
			if (!IsValidSlot(theDefinition.Slot) || theDefinition.Slot != theSlot)
			{
				LogFailure("equip", armorId, zombie, theSlot, "slot-mismatch:def=" + theDefinition.Slot);
				return false;
			}
			ModArmorRuntime old = GetSlot(zombie, theSlot);
			if (old != null) RemoveInternal(zombie, theSlot, old, ModArmorRemoveReason.Replaced, 0);
			if (GetSlot(zombie, theSlot) != null)
			{
				LogFailure("equip", armorId, zombie, theSlot, "slot-not-empty");
				return false;
			}
			ModArmorRuntime inst = new ModArmorRuntime
			{
				Definition = theDefinition,
				ArmorId = theDefinition.NamespacedId,
				Owner = zombie,
				Slot = theSlot,
				Health = theDefinition.Health,
				MaxHealth = theDefinition.Health,
				StateIndex = 0
			};
			SetSlot(zombie, theSlot, inst);
			TrackInstance(inst);
			ApplyEquipVisual(zombie, theSlot, inst);
			TryBehaviourOnEquip(zombie, theSlot, inst);
			ModArmorContext ctx = BuildContext(zombie, theSlot, inst);
			ModArmorEvents.RaiseEquipped(new ModArmorEventArgs
			{
				Zombie = zombie,
				ArmorId = ctx.ArmorId,
				Slot = theSlot,
				HealthBefore = theDefinition.Health,
				HealthAfter = inst.Health
			});
			return true;
		}

		private static ModArmorEventArgs BuildArmorEvent(Zombie theZombie, ModArmorSlot theSlot, ModArmorRuntime theInstance, int theBefore, int theAfter)
		{
			return BuildEventArgs(theZombie, theSlot, theInstance, theBefore, theAfter);
		}

		public static bool HasArmor(object zombie, ModArmorSlot slot)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "has-armor", string.Empty, slot, out z)) return false;
				return GetSlot(z, slot) != null;
			}
			catch (Exception ex) { LogException("HasArmor", ex); return false; }
		}

		public static bool Equip(object zombie, string armorId)
		{
			try
			{
				ModArmorDefinition def = ModArmorRegistry.GetArmorById(armorId);
				if (def == null || !def.IsActive)
				{
					LogFailure("equip", armorId, zombie as Zombie, def != null ? def.Slot : ModArmorSlot.Head, "unregistered");
					return false;
				}
				return EquipResolved(zombie, def.Slot, def);
			}
			catch (Exception ex) { LogException("Equip", ex); return false; }
		}

		public static bool EquipToSlot(object zombie, ModArmorSlot slot, string armorId)
		{
			try
			{
				if (!IsValidSlot(slot))
				{
					LogFailure("equip", armorId, zombie as Zombie, slot, "invalid-slot");
					return false;
				}
				ModArmorDefinition def = ModArmorRegistry.GetArmorById(armorId);
				if (def == null || !def.IsActive)
				{
					LogFailure("equip", armorId, zombie as Zombie, slot, "unregistered");
					return false;
				}
				if (def.Slot != slot)
				{
					LogFailure("equip", def.NamespacedId, zombie as Zombie, slot, "slot-mismatch:def=" + def.Slot);
					return false;
				}
				return EquipResolved(zombie, slot, def);
			}
			catch (Exception ex) { LogException("EquipToSlot", ex); return false; }
		}

		public static ModArmorInfo GetArmor(object zombie, ModArmorSlot slot)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "get-armor", string.Empty, slot, out z)) return null;
				return BuildInfo(GetSlot(z, slot), slot);
			}
			catch (Exception ex) { LogException("GetArmor", ex); return null; }
		}

		/// <summary>
		/// 重新把已装备防具的轨道/当前状态图像绑定到僵尸本体重动画。
		/// 用于 OnSpawn 时本体重动画尚未创建、或重动画被重建的场景；重复调用幂等，未就绪时返回 false 且不刷错误日志。
		/// </summary>
		public static bool RefreshVisual(object zombie, ModArmorSlot slot)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "refresh-visual", string.Empty, slot, out z)) return false;
				ModArmorRuntime inst = GetSlot(z, slot);
				if (inst == null || inst.Definition == null || !inst.Definition.IsActive) return false;
				ModArmorVisual visual = inst.Definition.Visual;
				if (visual == null) return false;
				Reanimation reanim = GetBodyReanimation(z);
				if (reanim == null) return false;
				if (!string.IsNullOrWhiteSpace(visual.TrackName) && !TrackExistsIgnoreCase(reanim, visual.TrackName)) return false;
				ApplyEquipVisual(z, slot, inst);
				return true;
			}
			catch (Exception ex) { LogException("RefreshVisual", ex); return false; }
		}

		public static int GetArmorHealth(object zombie, ModArmorSlot slot)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "get-health", string.Empty, slot, out z)) return -1;
				ModArmorRuntime inst = GetSlot(z, slot);
				return inst != null ? inst.Health : -1;
			}
			catch (Exception ex) { LogException("GetArmorHealth", ex); return -1; }
		}

		public static int GetArmorStateIndex(object zombie, ModArmorSlot slot)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "get-state", string.Empty, slot, out z)) return -1;
				ModArmorRuntime inst = GetSlot(z, slot);
				return inst != null ? inst.StateIndex : -1;
			}
			catch (Exception ex) { LogException("GetArmorStateIndex", ex); return -1; }
		}

		public static bool SetArmorHealth(object zombie, ModArmorSlot slot, int health)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "set-health", string.Empty, slot, out z)) return false;
				ModArmorRuntime inst = GetSlot(z, slot);
				if (inst == null)
				{
					LogFailure("set-health", string.Empty, z, slot, "no-armor");
					return false;
				}
				int before = inst.Health;
				int after = Math.Max(0, Math.Min(inst.MaxHealth, health));
				if (before == after) return true;
				inst.Health = after;
				if (after <= 0)
				{
					if (ReferenceEquals(GetSlot(z, slot), inst)) AdvanceState(z, slot, inst);
					// OnStateChange / ArmorStateChanged 可能在回调中（可重入地）治疗或替换该防具。
					if (ReferenceEquals(GetSlot(z, slot), inst) && inst.Health <= 0)
						RemoveInternal(z, slot, inst, ModArmorRemoveReason.Depleted, 0);
					return true;
				}
				AdvanceState(z, slot, inst);
				return true;
			}
			catch (Exception ex) { LogException("SetArmorHealth", ex); return false; }
		}

		public static bool RemoveArmor(object zombie, ModArmorSlot slot, ModArmorRemoveReason reason)
		{
			try
			{
				if (reason != ModArmorRemoveReason.Depleted && reason != ModArmorRemoveReason.Stolen && reason != ModArmorRemoveReason.Replaced
					&& reason != ModArmorRemoveReason.Scripted && reason != ModArmorRemoveReason.Killed)
				{
					LogFailure("remove", string.Empty, zombie as Zombie, slot, "invalid-reason:" + reason);
					return false;
				}
				Zombie z;
				if (!TryResolveLive(zombie, "remove", string.Empty, slot, out z)) return false;
				ModArmorRuntime inst = GetSlot(z, slot);
				if (inst == null)
				{
					LogFailure("remove", string.Empty, z, slot, "no-armor");
					return false;
				}
				return RemoveInternal(z, slot, inst, reason, 0);
			}
			catch (Exception ex) { LogException("RemoveArmor", ex); return false; }
		}

		public static bool TrySteal(object zombie, ModArmorSlot slot)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "steal", string.Empty, slot, out z)) return false;
				ModArmorRuntime inst = GetSlot(z, slot);
				if (inst == null || inst.Definition == null)
				{
					LogFailure("steal", string.Empty, z, slot, "no-armor");
					return false;
				}
				if (!inst.Definition.Stealable)
				{
					LogFailure("steal", inst.Definition.NamespacedId, z, slot, "not-stealable");
					return false;
				}
				return RemoveInternal(z, slot, inst, ModArmorRemoveReason.Stolen, 0);
			}
			catch (Exception ex) { LogException("TrySteal", ex); return false; }
		}

		public static bool IsStealable(object zombie, ModArmorSlot slot)
		{
			try
			{
				Zombie z;
				if (!TryResolveLive(zombie, "is-stealable", string.Empty, slot, out z)) return false;
				ModArmorRuntime inst = GetSlot(z, slot);
				return inst != null && inst.Definition != null && inst.Definition.Stealable;
			}
			catch (Exception ex) { LogException("IsStealable", ex); return false; }
		}

		/// <summary>引擎伤害分池接缝。Hand=shield 语义（bit0 跳过），Head=helm 语义（恒吸收余账）。</summary>
		internal static int ApplySplit(Zombie theZombie, ref int theDamage, uint theFlags, ModArmorSlot theSlot)
		{
			int num = theDamage;
			if (theZombie == null || !IsValidSlot(theSlot)) return num;
			try
			{
				ModArmorRuntime inst = GetSlot(theZombie, theSlot);
				if (inst == null) return num;
				if (theSlot == ModArmorSlot.Hand && (theFlags & DAMAGE_FLAG_BYPASSES_SHIELD) != 0) return num;
				if (num <= 0) return num;
				int before = inst.Health;
				int absorbed = Math.Min(Math.Max(0, before), num);
				int after = before - absorbed;
				inst.Health = after;
				num -= absorbed;
				theDamage = num;
				ModArmorEvents.RaiseAbsorbed(new ModArmorDamageEventArgs
				{
					Zombie = theZombie,
					ArmorId = GetArmorId(inst),
					Slot = theSlot,
					HealthBefore = before,
					HealthAfter = after,
					Absorbed = absorbed,
					Overflow = num,
					DamageFlags = theFlags
				});
				if (!ReferenceEquals(GetSlot(theZombie, theSlot), inst)) return num;
				if (inst.Health <= 0)
				{
					RemoveInternal(theZombie, theSlot, inst, ModArmorRemoveReason.Depleted, theFlags);
					return num;
				}
				AdvanceState(theZombie, theSlot, inst);
				return num;
			}
			catch (Exception ex)
			{
				LogException("ApplySplit", ex);
				return num;
			}
		}

		/// <summary>死亡/回池清理：清除两槽运行时状态、释放美术引用并派发 Killed 语义事件（不生成破损粒子/音效）。</summary>
		internal static void ReleaseOnZombieDeath(Zombie theZombie)
		{
			if (theZombie == null) return;
			for (int i = 0; i < 2; i++)
			{
				ModArmorSlot slot = i == 0 ? ModArmorSlot.Head : ModArmorSlot.Hand;
				ModArmorRuntime inst = GetSlot(theZombie, slot);
				if (inst == null) continue;
				try { RemoveInternal(theZombie, slot, inst, ModArmorRemoveReason.Killed, DAMAGE_FLAG_BYTES_SAFE); }
				catch (Exception ex) { LogException("ReleaseOnZombieDeath", ex); SetSlot(theZombie, slot, null); UntrackInstance(inst); ReleaseAppliedImage(inst); }
			}
		}

		private const uint DAMAGE_FLAG_BYTES_SAFE = 0u;

		/// <summary>不派发事件的紧急引用释放（仅在对象池 Reset 已越过正常死亡路径时兜底）。</summary>
		internal static void ReleaseOrphanedReferencesOnReset(Zombie theZombie)
		{
			if (theZombie == null) return;
			try
			{
				for (int i = 0; i < 2; i++)
				{
					ModArmorSlot slot = i == 0 ? ModArmorSlot.Head : ModArmorSlot.Hand;
					ModArmorRuntime inst = GetSlot(theZombie, slot);
					if (inst == null) continue;
					ReleaseAppliedImage(inst);
					UntrackInstance(inst);
					SetSlot(theZombie, slot, null);
				}
			}
			catch (Exception ex) { LogException("ReleaseOrphanedReferencesOnReset", ex); }
		}

		/// <summary>供存档层读取实例的稳定 Id 与当前生命；不依赖注册表，因此模组卸载后的孤儿仍可保存。</summary>
		internal static bool TryGetSavedArmor(Zombie theZombie, ModArmorSlot theSlot, out string theArmorId, out int theHealth)
		{
			theArmorId = string.Empty;
			theHealth = 0;
			try
			{
				ModArmorRuntime inst = GetSlot(theZombie, theSlot);
				if (inst == null || inst.Health <= 0) return false;
				string id = GetArmorId(inst);
				if (string.IsNullOrWhiteSpace(id)) return false;
				theArmorId = id;
				theHealth = inst.Health;
				return true;
			}
			catch (Exception ex) { LogException("TryGetSavedArmor", ex); return false; }
		}

		/// <summary>读档时用保存值重建两槽；不触发装备/状态事件，缺失定义时保留为可重新接管的孤儿实例。</summary>
		internal static void RestoreSavedSlots(Zombie theZombie, string theHeadId, int theHeadHealth, string theHandId, int theHandHealth)
		{
			if (theZombie == null) return;
			try
			{
				ReleaseOrphanedReferencesOnReset(theZombie);
				RestoreSavedSlot(theZombie, ModArmorSlot.Head, theHeadId, theHeadHealth);
				RestoreSavedSlot(theZombie, ModArmorSlot.Hand, theHandId, theHandHealth);
			}
			catch (Exception ex) { LogException("RestoreSavedSlots", ex); }
		}

		private static void RestoreSavedSlot(Zombie theZombie, ModArmorSlot theSlot, string theSavedId, int theSavedHealth)
		{
			if (string.IsNullOrWhiteSpace(theSavedId)) return;
			string id = theSavedId.Trim();
			if (theSavedHealth <= 0)
			{
				LogFailure("restore", id, theZombie, theSlot, "invalid-health:" + theSavedHealth);
				return;
			}
			ModArmorDefinition def = ModArmorRegistry.GetArmorById(id);
			if (def != null && (!IsValidSlot(def.Slot) || def.Slot != theSlot))
			{
				LogFailure("restore", id, theZombie, theSlot, "slot-mismatch:def=" + (def != null ? def.Slot : ModArmorSlot.Head));
				return;
			}
			bool known = def != null && def.IsActive;
			int maxHealth = known ? def.Health : Math.Max(1, theSavedHealth);
			int health = Math.Max(1, Math.Min(maxHealth, theSavedHealth));
			ModArmorRuntime inst = new ModArmorRuntime
			{
				Definition = known ? def : null,
				ArmorId = known ? def.NamespacedId : id,
				Owner = theZombie,
				Slot = theSlot,
				Health = health,
				MaxHealth = maxHealth,
				StateIndex = known ? CalculateStateIndex(def, health, maxHealth) : 0
			};
			SetSlot(theZombie, theSlot, inst);
			TrackInstance(inst);
			if (known)
			{
				ApplyEquipVisual(theZombie, theSlot, inst);
			}
			else
			{
				Log("restore orphan armor='" + id + "' slot=" + theSlot + " health=" + health + " (definition not registered)");
			}
		}

		/// <summary>模组重新注册同名防具后，重新绑定孤儿实例的数值定义并重建视觉；不重复触发 OnEquip。</summary>
		internal static void RehydrateForDefinition(ModArmorDefinition theDefinition)
		{
			if (theDefinition == null || !theDefinition.IsActive || string.IsNullOrEmpty(theDefinition.NamespacedId)) return;
			ModArmorRuntime[] snapshot;
			lock (sInstancesLock)
			{
				List<ModArmorRuntime> live = new List<ModArmorRuntime>();
				for (int i = sInstances.Count - 1; i >= 0; i--)
				{
					ModArmorRuntime instance;
					if (!sInstances[i].TryGetTarget(out instance)) { sInstances.RemoveAt(i); continue; }
					live.Add(instance);
				}
				snapshot = live.ToArray();
			}
			for (int i = 0; i < snapshot.Length; i++)
			{
				ModArmorRuntime inst = snapshot[i];
				if (inst == null) continue;
				string storedId = GetArmorId(inst);
				if (!string.Equals(storedId, theDefinition.NamespacedId, StringComparison.OrdinalIgnoreCase)) continue;
				if (inst.Slot != theDefinition.Slot)
				{
					Log("rehydrate skipped armor='" + storedId + "' reason=slot-mismatch:stored=" + inst.Slot + ",def=" + theDefinition.Slot);
					continue;
				}
				Zombie owner = inst.Owner;
				if (owner == null || !ReferenceEquals(GetSlot(owner, inst.Slot), inst))
				{
					UntrackInstance(inst);
					continue;
				}
				try
				{
					ClearArmorVisual(owner, inst.Slot, inst);
				}
				catch (Exception ex) { LogException("rehydrate-visual-clear", ex); }
				inst.Definition = theDefinition;
				inst.ArmorId = theDefinition.NamespacedId;
				inst.MaxHealth = theDefinition.Health;
				if (inst.Health > inst.MaxHealth) inst.Health = inst.MaxHealth;
				if (inst.Health < 1) inst.Health = 1;
				inst.StateIndex = CalculateStateIndex(theDefinition, inst.Health, inst.MaxHealth);
				try { ApplyEquipVisual(owner, inst.Slot, inst); }
				catch (Exception ex) { LogException("rehydrate-visual", ex); }
			}
		}
	}
}
