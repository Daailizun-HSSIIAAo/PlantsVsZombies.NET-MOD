using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Sexy.TodLib
{
	
	internal class ReanimatorTrackInstance
	{
		
		public static void PreallocateMemory()
		{
			for (int i = 0; i < 10000; i++)
			{
				new ReanimatorTrackInstance().PrepareForReuse();
			}
		}

		
		public static ReanimatorTrackInstance GetNewReanimatorTrackInstance()
		{
			if (ReanimatorTrackInstance.unusedObjects.Count > 0)
			{
				return ReanimatorTrackInstance.unusedObjects.Pop();
			}
			return new ReanimatorTrackInstance();
		}

		
		public void PrepareForReuse()
		{
			this.Reset();
			ReanimatorTrackInstance.unusedObjects.Push(this);
		}

		
		public override string ToString()
		{
			return string.Format("Group: {0}", this.mRenderGroup);
		}

		
		private ReanimatorTrackInstance()
		{
			this.Reset();
		}

		
		/// <summary>由 ModAnimTrackApi 租用的 MOD 美术图像；轨道实例回池/重置时释放，防止换图后旧纹理常驻。</summary>
		internal Image mModLeasedImage;
		private void Reset()
		{
			if (this.mModLeasedImage != null) Lawn.Modding.ModAnimTrackApi.ReleaseTrackLease(this);
			if (this.mBlendTransform != null)
			{
				this.mBlendTransform.PrepareForReuse();
			}
			this.mBlendTransform = null;
			this.mBlendCounter = 0;
			this.mBlendTime = 0;
			this.mShakeOverride = 0f;
			this.mShakeX = 0f;
			this.mShakeY = 0f;
			this.mAttachmentID = null;
			this.mRenderGroup = 0;
			this.mIgnoreClipRect = false;
			this.mTruncateDisappearingFrames = true;
			this.mImageOverride = null;
			this.mTrackColor = new SexyColor(Color.White);
			this.mIgnoreColorOverride = false;
			this.mIgnoreExtraAdditiveColor = false;
			this.mModHasTransformOverride = false;
			this.mModOffsetX = 0f; this.mModOffsetY = 0f; this.mModRotationDegrees = 0f;
			this.mModScaleX = 1f; this.mModScaleY = 1f;
			this.mModRecolorSet = false;
			this.mModRecolorEnabled = false;
			this.mModRecolorColor = Color.White;
			this.mModRecolorStrength = 0f;
			this.mModMultiplyTintSet = false;
			this.mModMultiplyTintColor = new SexyColor(Color.White);
		}

		
		public byte mBlendCounter;

		
		public byte mBlendTime;

		
		public ReanimatorTransform mBlendTransform;

		
		public float mShakeOverride;

		
		public float mShakeX;

		
		public float mShakeY;

		
		public Attachment mAttachmentID;

		
		public Image mImageOverride;

		
		public int mRenderGroup;

		
		public SexyColor mTrackColor;

		
		public bool mIgnoreClipRect;

		// MOD 运行时轨道变换调节（不写入重动画定义/存档；对象池复用时自动清除）。
		public bool mModHasTransformOverride;
		public float mModOffsetX;
		public float mModOffsetY;
		public float mModRotationDegrees;
		public float mModScaleX = 1f;
		public float mModScaleY = 1f;

		// MOD 分轨道外观：GPU 色彩覆盖与分轨道原版乘法染色（均为运行时值，回池清零）。
		internal bool mModRecolorSet;
		internal bool mModRecolorEnabled;
		internal Color mModRecolorColor = Color.White;
		internal float mModRecolorStrength;
		internal bool mModMultiplyTintSet;
		internal SexyColor mModMultiplyTintColor = new SexyColor(Color.White);

		
		public bool mTruncateDisappearingFrames;

		
		public bool mIgnoreColorOverride;

		
		public bool mIgnoreExtraAdditiveColor;

		
		private static Stack<ReanimatorTrackInstance> unusedObjects = new Stack<ReanimatorTrackInstance>();
	}
}
