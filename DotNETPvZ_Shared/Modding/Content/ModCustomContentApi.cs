using System;
using Lawn;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>
	/// 通用空类型哨兵：用于可新增内容的“零原版基线”入口（子弹 VisualType、植物 VisualSeedType、僵尸 BaseZombieType）。
	/// 显式填 -1 表示 Empty：不套用原版默认图像/命中特效，由 MOD 的渲染与行为回调完全自定义；不填时保持各定义原有默认值不变。
	/// </summary>
	public static class ModEmptyType
	{
		public const int Value = -1;
		public static bool IsEmpty(int theType) { return theType == Value; }
	}

	/// <summary>僵尸阵营/植物阵营自定义子弹的命中前伤害回调（可修改 damage；与 ModProjectileBehaviour 可同时使用）。</summary>
	public delegate void ModProjectileImpactCallback(ModProjectileContext theCtx, ModZombieContext theTarget, ref int theDamage);
	public delegate void ModProjectilePlantHitCallback(ModProjectileContext theCtx, ModPlantContext thePlant, ref int theDamage);
	/// <summary>自定义渲染回调：Empty 空模板时负责完整绘制，非空外观时作为默认绘制后的额外覆盖层；坐标为棋盘像素绝对坐标（与 Board 的 mX/mY 对齐），角度为弧度。</summary>
	public delegate void ModDrawCallback(object theEntity, ModDrawContext theDraw);
	/// <summary>僵尸受伤回调：返回 true 取消本次伤害（在 Behaviour.OnTakeDamage 之前执行）。</summary>
	public delegate bool ModZombieTakeDamageCallback(ModZombieContext theCtx, ref int theDamage, ref uint theDamageFlags);

	/// <summary>
	/// MOD 自定义渲染画布：包装游戏 Graphics，只暴露稳定的绘制原语，避免公开内部渲染类型。
	/// DrawArt 的坐标单位为棋盘像素（0..棋盘宽/高），内部按 Constants.S 与 Board.mX/mY 转为屏幕坐标并参与当前裁剪矩形。
	/// </summary>
	public sealed class ModDrawContext
	{
		internal Graphics mGraphics;
		internal Board mBoard;
		internal string mOwnerId;
		public object Entity;
		/// <summary>当前绘制所属棋盘对象（Board）；无棋盘上下文时为 null。</summary>
		public object Board { get { return this.mBoard; } }
		/// <summary>当前绘制所属 MOD Owner Id。</summary>
		public string OwnerId { get { return this.mOwnerId; } }
		internal ModDrawContext(Graphics theGraphics, Board theBoard, string theOwnerId, object theEntity)
		{
			this.mGraphics = theGraphics; this.mBoard = theBoard; this.mOwnerId = theOwnerId; this.Entity = theEntity;
		}

		/// <summary>
		/// 绘制自定义美术图集的一帧：artId 可为 ModArtRegistry 的本地名/owner:local 注册 Id、资源包覆盖 Id 或原版 IMAGE_* 图集名。centerX/Y 为棋盘像素坐标（绘制时加上 Board.mX/mY），rotation 为弧度，mirror=true 时以负 X 缩放做水平翻转；
		/// frame/row 越界时夹到图集有效范围，r/g/b/alpha 夹到 0..255，scale 为 NaN/无穷大时按 1；绘制后恢复 Graphics 的着色/绘制模式。返回是否成功绘制（参数为空、图集不存在或绘制异常返回 false）。
		/// </summary>
		public bool DrawArt(string theArtId, float theCenterX, float theCenterY, float theRotation = 0f, float theScaleX = 1f, float theScaleY = 1f, int theFrame = 0, int theRow = 0, bool theMirror = false, int theR = 255, int theG = 255, int theB = 255, int theAlpha = 255)
		{
			if (this.mGraphics == null || string.IsNullOrWhiteSpace(theArtId)) return false;
			Image image = ModArtRegistry.AcquireImageForOwner(theArtId.Trim(), this.mOwnerId);
			if (image == null) return false;
			try
			{
				int celWidth = image.GetCelWidth(); int celHeight = image.GetCelHeight();
				int cols = Math.Max(1, image.mNumCols); int rows = Math.Max(1, image.mNumRows);
				int frame = Math.Max(0, Math.Min(cols - 1, theFrame)); int row = Math.Max(0, Math.Min(rows - 1, theRow));
				TRect src = new TRect(celWidth * frame, celHeight * row, celWidth, celHeight);
				int bx = this.mBoard != null ? this.mBoard.mX : 0; int by = this.mBoard != null ? this.mBoard.mY : 0;
				float sx = float.IsNaN(theScaleX) || float.IsInfinity(theScaleX) ? 1f : theScaleX;
				float sy = float.IsNaN(theScaleY) || float.IsInfinity(theScaleY) ? 1f : theScaleY;
				if (theMirror) sx = -Math.Abs(sx);
				float rot = float.IsNaN(theRotation) || float.IsInfinity(theRotation) ? 0f : theRotation;
				SexyTransform2D transform = default(SexyTransform2D);
				TodCommon.TodScaleRotateTransformMatrix(ref transform.mMatrix, theCenterX * Constants.S + bx, theCenterY * Constants.S + by, rot, sx, sy);
				SexyColor color = new SexyColor(Math.Max(0, Math.Min(255, theR)), Math.Max(0, Math.Min(255, theG)), Math.Max(0, Math.Min(255, theB)), Math.Max(0, Math.Min(255, theAlpha)));
				bool oldColorize = this.mGraphics.mColorizeImages;
				Graphics.DrawMode oldMode = this.mGraphics.mDrawMode;
				try
				{
					this.mGraphics.SetColorizeImages(false);
					this.mGraphics.SetDrawMode(Graphics.DrawMode.DRAWMODE_NORMAL);
					TodCommon.TodBltMatrix(this.mGraphics, image, transform.mMatrix, ref this.mGraphics.mClipRect, color, this.mGraphics.mDrawMode, src);
				}
				finally
				{
					this.mGraphics.SetDrawMode(oldMode); this.mGraphics.SetColorizeImages(oldColorize);
				}
				return true;
			}
			catch { return false; }
			finally { try { ModArtRegistry.ReleaseParticleImage(image); } catch { } }
		}
	}
}
