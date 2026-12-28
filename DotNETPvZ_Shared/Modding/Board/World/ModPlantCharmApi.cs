using System;
using Lawn;

namespace Lawn.Modding
{
	/// <summary>宿主原生植物魅惑状态 API：永久倒戈到僵尸阵营，随原版棋盘存档保存；无需外部 MOD 注入逻辑。</summary>
	public static class ModPlantCharmApi
	{
		/// <summary>植物是否处于魅惑/倒戈状态。无效对象或已死亡返回 false。</summary>
		public static bool IsCharmed(object thePlant)
		{
			Plant p = thePlant as Plant;
			return p != null && !p.mDead && p.mMindControlled;
		}

		/// <summary>魅惑一株存活植物：永久倒戈为敌方，直到被普通植物击杀或调用 Restore。已魅惑时幂等返回 true。</summary>
		public static bool Charm(object thePlant)
		{
			Plant p = thePlant as Plant;
			if (p == null || p.mDead || p.mPlantHealth <= 0) return false;
			if (p.mMindControlled) return true;
			p.mMindControlled = true;
			p.mCharmAttackCooldown = 50;
			p.mTargetZombieID = null;
			p.mDoSpecialCountdown = 0;
			p.mRecentlyEatenCountdown = 0;
			// 正在啃食/瞄准该植物的僵尸立刻丢失目标；之后按新阵营完全无视它。
			if (p.mBoard != null && p.mBoard.mZombies != null)
			{
				for (int i = 0; i < p.mBoard.mZombies.Count; i++)
				{
					Zombie z = p.mBoard.mZombies[i];
					if (z != null && ReferenceEquals(z.mTargetPlantID, p)) z.mTargetPlantID = null;
				}
			}
			return true;
		}

		/// <summary>解除魅惑，恢复为玩家植物；不清除其原生技能计时/其他 MOD 状态。</summary>
		public static bool Restore(object thePlant)
		{
			Plant p = thePlant as Plant;
			if (p == null || p.mDead || !p.mMindControlled) return false;
			p.mMindControlled = false;
			p.mCharmAttackCooldown = 0;
			return true;
		}
	}
}
