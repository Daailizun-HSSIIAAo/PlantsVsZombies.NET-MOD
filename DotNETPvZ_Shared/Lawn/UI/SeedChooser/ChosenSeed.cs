using System;

namespace Lawn
{
	
	internal class ChosenSeed
	{
		
		public int mX;

		
		public int mY;

		
		public int mTimeStartMotion;

		
		public int mTimeEndMotion;

		
		public int mStartX;

		
		public int mStartY;

		
		public int mEndX;

		
		public int mEndY;

		
		public SeedType mSeedType;

		
		public ChosenSeedState mSeedState;

		
		public int mSeedIndexInBank;

		
		public bool mRefreshing;

		
		public int mRefreshCounter;

		
		public SeedType mImitaterType;

		
		public bool mCrazyDavePicked;

		/// <summary>选卡阶段长按选定的入场形态索引（Loadout 配置，进入关卡时复制到 SeedPacket；默认0）。</summary>
		public int mModEntryFormIndex;
	}
}
