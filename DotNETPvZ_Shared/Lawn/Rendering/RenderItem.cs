using System;
using System.Collections.Generic;
using Lawn.Modding;
using Sexy.TodLib;

namespace Lawn
{
	
	internal class RenderItem : IComparable, IComparable<RenderItem>
	{
		
		public static void PreallocateMemory()
		{
			for (int i = 0; i < 2048; i++)
			{
				new RenderItem().PrepareForReuse();
			}
		}

		
		public static RenderItem GetNewRenderItem()
		{
			if (RenderItem.unusedObjects.Count > 0)
			{
				return RenderItem.unusedObjects.Pop();
			}
			return new RenderItem();
		}

		
		public void PrepareForReuse()
		{
			this.Reset();
			RenderItem.unusedObjects.Push(this);
		}

		/// <summary>
		/// 渲染列表槽位每帧会被原地排序后复用：写入新条目前清空所有实体引用，
		/// 避免旧条目的 mGameObject / mMower / mGridItem 等残留影响缩放锚点或绘制。
		/// </summary>
		internal void ClearPayload()
		{
			this.mGameObject = null;
			this.mPlant = null;
			this.mZombie = null;
			this.mCoin = null;
			this.mProjectile = null;
			this.mCursorPreview = null;
			this.mParticleSytem = null;
			this.mReanimation = null;
			this.mGridItem = null;
			this.mMower = null;
			this.mModGridItem = null;
			this.mModCoin = null;
			this.mModWorldDraw = null;
		}

		
		private RenderItem()
		{
			this.Reset();
		}

		
		private void Reset()
		{
			long num = RenderItem.nextId;
			RenderItem.nextId = num + 1L;
			this.id = num;
			if (RenderItem.nextId == 9223372036854775807L)
			{
				RenderItem.nextId = 0L;
			}
			this.mRenderObjectType = (RenderObjectType)0;
			this.mZPos = 0;
			this.mGameObject = null;
			this.mPlant = null;
			this.mZombie = null;
			this.mCoin = null;
			this.mProjectile = null;
			this.mCursorPreview = null;
			this.mParticleSytem = null;
			this.mReanimation = null;
			this.mGridItem = null;
			this.mMower = null;
			this.mGameObject = null;
			this.mPlant = null;
			this.mZombie = null;
			this.mCoin = null;
			this.mProjectile = null;
			this.mCursorPreview = null;
			this.mParticleSytem = null;
			this.mReanimation = null;
			this.mGridItem = null;
			this.mMower = null;
			this.mBossPart = BossPart.BOSS_PART_BACK_LEG;
			this.mBoardGridY = 0;
			this.mModGridItem = null;
			this.mModCoin = null;
			this.mModWorldDraw = null;
		}

		
		public static int CompareByZ(RenderItem a, RenderItem b)
		{
			if (a == null && b == null)
			{
				return 0;
			}
			if (a == null)
			{
				return -1;
			}
			if (b == null)
			{
				return 1;
			}
			if (a.mZPos == b.mZPos)
			{
				return (int)(a.id - b.id);
			}
			return a.mZPos - b.mZPos;
		}

		
		int IComparable.CompareTo(object toCompare)
		{
			return CompareDepth((RenderItem)toCompare);
		}

		int IComparable<RenderItem>.CompareTo(RenderItem other)
		{
			return other == null ? 1 : CompareDepth(other);
		}

		private int CompareDepth(RenderItem renderItem)
		{
			if (this.mZPos == renderItem.mZPos)
			{
				return this.id.CompareTo(renderItem.id);
			}
			return this.mZPos.CompareTo(renderItem.mZPos);
		}

		
		public RenderObjectType mRenderObjectType;

		
		public int mZPos;

		
		public GameObject mGameObject;

		
		public Plant mPlant;

		
		public Zombie mZombie;

		
		public Coin mCoin;

		
		public Projectile mProjectile;

		
		public CursorPreview mCursorPreview;

		
		public TodParticleSystem mParticleSytem;

		
		public Reanimation mReanimation;

		
		public GridItem mGridItem;

		
		public LawnMower mMower;

		
		public BossPart mBossPart;

		
		public int mBoardGridY;

		// ---- MOD 世界层条目（自定义格位物品 / 金币 / 注册绘制回调） ----
		public ModGridItem mModGridItem;

		public ModCoin mModCoin;

		public ModWorldDrawRegistration mModWorldDraw;

		
		private static long nextId;

		
		public long id;

		
		private static Stack<RenderItem> unusedObjects = new Stack<RenderItem>(2048);
	}
}
