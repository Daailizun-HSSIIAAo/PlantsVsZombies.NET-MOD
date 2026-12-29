using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Sexy
{
	
	internal class PrimitiveBatch : IDisposable
	{
		
		public PrimitiveBatch(GraphicsDevice graphicsDevice)
		{
			if (graphicsDevice == null)
			{
				throw new ArgumentNullException("graphicsDevice");
			}
			this.device = graphicsDevice;
			this.basicEffect = new BasicEffect(graphicsDevice);
			this.basicEffect.VertexColorEnabled = true;
			this.basicEffect.LightingEnabled = false;
			this.basicEffect.FogEnabled = false;
			try
			{
				// WindowsDX 的 GraphicsDevice 类型名与 DesktopGL 相同（均为 Microsoft.Xna.Framework.Graphics.GraphicsDevice），
				// 不能靠类型名判后端；直接先试 DirectX_11 字节码（错误后端会迅速报 different platform），失败再试 OpenGL。
				byte[] primary = Convert.FromBase64String(RecolorShaderData.DxBase64);
				byte[] fallback = Convert.FromBase64String(RecolorShaderData.GlBase64);
				string firstError = string.Empty;
				try { this.modRecolorEffect = new Effect(graphicsDevice, primary); }
				catch (Exception ex1)
				{
					firstError = ex1.ToString();
					try { this.modRecolorEffect = new Effect(graphicsDevice, fallback); }
					catch (Exception ex2) { this.modRecolorLoadError = "primary=" + firstError + " || fallback=" + ex2; }
				}
			}
			catch (Exception ex) { this.modRecolorEffect = null; this.modRecolorLoadError = ex.GetType().Name + ":" + ex.Message; }
		}

		
		public void SetupMatrices()
		{
			int backBufferWidth = Math.Max(1, this.device.PresentationParameters.BackBufferWidth);
			int backBufferHeight = Math.Max(1, this.device.PresentationParameters.BackBufferHeight);
			ScreenScales scales = GlobalStaticVars.gSexyAppBase != null ? GlobalStaticVars.gSexyAppBase.mScreenScales : null;
			float scaleX = scales != null && scales.ScaleX > 0.00001f ? scales.ScaleX : (float)backBufferWidth / 800f;
			float scaleY = scales != null && scales.ScaleY > 0.00001f ? scales.ScaleY : (float)backBufferHeight / 480f;
			float transX = scales != null ? scales.TranslationX : 0f;
			float transY = scales != null ? scales.TranslationY : 0f;
			int virtualWidth = scales != null ? scales.VirtualWidth : 800;
			int virtualHeight = scales != null ? scales.VirtualHeight : 480;
			float offsetX = transX / scaleX;
			float offsetY = transY / scaleY;
			this.basicEffect.View = Matrix.CreateOrthographicOffCenter(
				-offsetX,
				virtualWidth + offsetX,
				virtualHeight + offsetY,
				-offsetY,
				0f,
				1f);
			this.screenWidth = backBufferWidth;
			this.screenHeight = backBufferHeight;
			this.screenScaleVersion = scales != null ? scales.Version : 0;
		}

		
		public void Draw(Image img, TRect destination, TRect source, Color colour, bool extraOffset, bool sourceOffsetsUsed)
		{
			Matrix? matrix = default(Matrix?);
			this.Draw(img, destination, source, ref matrix, Vector2.Zero, colour, extraOffset, sourceOffsetsUsed, PrimitiveBatchEffects.None);
		}

		
		public void Draw(Image img, TRect destination, TRect source, Color colour, bool extraOffset, bool sourceOffsetsUsed, PrimitiveBatchEffects effects)
		{
			Matrix? matrix = default(Matrix?);
			this.Draw(img, destination, source, ref matrix, Vector2.Zero, colour, extraOffset, sourceOffsetsUsed, effects);
		}

		
		public void Draw(Image img, TRect destination, TRect source, ref Matrix transform, Vector2 center, Color colour, bool extraOffset, bool sourceOffsetsUsed, bool recolor = false, Color recolorColor = default(Color), float recolorStrength = 0f)
		{
			Matrix? matrix = new Matrix?(transform);
			this.Draw(img, destination, source, ref matrix, center, colour, extraOffset, sourceOffsetsUsed, PrimitiveBatchEffects.None, recolor, recolorColor, recolorStrength);
		}

		
		public void DrawRotatedScaled(Image img, TRect destination, TRect source, Vector2 center, float rotation, Vector2 scale, Color colour, bool extraOffset, bool sourceOffsetsUsed, PrimitiveBatchEffects effects)
		{
			Matrix? matrix = new Matrix?(Matrix.CreateTranslation((float)(-(float)this.OffsetX), (float)(-(float)this.OffsetY), 0f) * Matrix.CreateScale(scale.X, scale.Y, 1f) * Matrix.CreateRotationZ(rotation) * Matrix.CreateTranslation((float)destination.mX, (float)destination.mY, 0f));
			destination.mX = 0;
			destination.mY = 0;
			destination.mWidth = source.mWidth;
			destination.mHeight = source.mHeight;
			this.Draw(img, destination, source, ref matrix, center, colour, false, sourceOffsetsUsed, effects);
		}

		
		public void Draw(Image img, TRect destination, TRect source, ref Matrix? transform, Vector2 center, Color colour, bool extraOffset, bool sourceOffsetsUsed, PrimitiveBatchEffects effects, bool recolor = false, Color recolorColor = default(Color), float recolorStrength = 0f)
		{
			if (destination.IsEmpty)
			{
				return;
			}
			if (transform != null)
			{
				Matrix value = transform.Value;
				value.M41 += value.M11 * -center.X + value.M21 * -center.Y;
				value.M42 += value.M12 * -center.X + value.M22 * -center.Y;
				this.Transform = value;
				this.mHasTransform = true;
				// 精灵/重动画只使用二维仿射矩阵。原 Vector3.Transform 还要无条件计算 Z 行与投影项；
				// 对严格二维矩阵直接按 X/Y 两行变换（结果数学上相同），逐顶点省去多余乘法。
				this.mAffine2DTransform = value.M13 == 0f && value.M23 == 0f && value.M31 == 0f && value.M32 == 0f && value.M33 == 1f && value.M43 == 0f;
			}
			else
			{
				this.Transform = Matrix.Identity;
				this.mHasTransform = false;
			}
			// 仅纹理绘制且 MOD 开启颜色覆盖时切换像素着色器；普通原版/其它 MOD 继续走原 BasicEffect。
			this.ApplyModRecolor(recolor && img != null, recolorColor, recolorStrength);
			this.Texture = img;
			// Reserve the quad as a whole. A flush between its vertices and indices
			// would leave the new batch pointing into the previous vertex buffer.
			Reserve(4, 6);
			this.vertex.Color = colour;
			if (extraOffset)
			{
				destination.mX -= this.OffsetX;
				destination.mY -= this.OffsetY;
			}
			if (sourceOffsetsUsed)
			{
				source.mX += img.mS;
				source.mY += img.mT;
				source.mWidth -= img.GetCelWidth() - source.mWidth;
				source.mHeight -= img.GetCelHeight() - source.mHeight;
			}
			bool flag = effects == PrimitiveBatchEffects.MirrorHorizontally;
			bool flag2 = effects == PrimitiveBatchEffects.MirrorVertically;
			float y = (float)(source.mY + (flag2 ? source.mHeight : 0)) / (float)img.Texture.Height;
			float y2 = (float)(source.mY + (flag2 ? 0 : source.mHeight)) / (float)img.Texture.Height;
			float x = (float)(source.mX + (flag ? source.mWidth : 0)) / (float)img.Texture.Width;
			float x2 = (float)(source.mX + (flag ? 0 : source.mWidth)) / (float)img.Texture.Width;
			float z = 0f;
			this.vertex.Position.X = (float)destination.mX;
			this.vertex.Position.Y = (float)destination.mY;
			this.vertex.Position.Z = z;
			this.vertex.TextureCoordinate.X = x;
			this.vertex.TextureCoordinate.Y = y;
			this.WriteVertex(ref this.vertex);
			short num = (short)(this.positionInBuffer - 1);
			this.vertex.Position.X = (float)(destination.mX + destination.mWidth);
			this.vertex.Position.Y = (float)destination.mY;
			this.vertex.TextureCoordinate.X = x2;
			this.WriteVertex(ref this.vertex);
			short num2 = (short)(this.positionInBuffer - 1);
			this.vertex.Position.X = (float)destination.mX;
			this.vertex.Position.Y = (float)(destination.mY + destination.mHeight);
			this.vertex.TextureCoordinate.X = x;
			this.vertex.TextureCoordinate.Y = y2;
			this.WriteVertex(ref this.vertex);
			short num3 = (short)(this.positionInBuffer - 1);
			this.vertex.Position.X = (float)(destination.mX + destination.mWidth);
			this.vertex.Position.Y = (float)(destination.mY + destination.mHeight);
			this.vertex.TextureCoordinate.X = x2;
			this.WriteVertex(ref this.vertex);
			short num4 = (short)(this.positionInBuffer - 1);
			this.indices[this.positionInIndexBuffer++] = num;
			this.indices[this.positionInIndexBuffer++] = num2;
			this.indices[this.positionInIndexBuffer++] = num3;
			this.indices[this.positionInIndexBuffer++] = num2;
			this.indices[this.positionInIndexBuffer++] = num4;
			this.indices[this.positionInIndexBuffer++] = num3;
			this.primitiveCount += 2;
		}

		
		public void Dispose()
		{
			this.Dispose(true);
			GC.SuppressFinalize(this);
		}

		
		protected virtual void Dispose(bool disposing)
		{
			if (disposing && !this.isDisposed)
			{
				if (this.basicEffect != null)
				{
					this.basicEffect.Dispose();
					if (this.modRecolorEffect != null) this.modRecolorEffect.Dispose();
					this.rasterizerState.Dispose();
				}
				this.isDisposed = true;
			}
		}

		
		public void Restart()
		{
			this.Begin(this.primitiveType, this.OffsetX, this.OffsetY, new Matrix?(this.Transform), this.Texture, this.lastUsedSamplerState);
		}

		
		public void Begin(PrimitiveType primitiveType, int offsetX, int offsetY, Matrix? transform, Image texture, SamplerState st)
		{
			this.device.RasterizerState = this.rasterizerState;
			if (this.hasBegun)
			{
				throw new InvalidOperationException("End must be called before Begin can be called again.");
			}
			ScreenScales scales = GlobalStaticVars.gSexyAppBase != null ? GlobalStaticVars.gSexyAppBase.mScreenScales : null;
			int currentScaleVersion = scales != null ? scales.Version : 0;
			if (this.screenWidth != this.device.PresentationParameters.BackBufferWidth
				|| this.screenHeight != this.device.PresentationParameters.BackBufferHeight
				|| this.screenScaleVersion != currentScaleVersion)
			{
				this.SetupMatrices();
			}
			if (primitiveType == PrimitiveType.LineStrip || primitiveType == PrimitiveType.TriangleStrip)
			{
				throw new NotSupportedException("The specified primitiveType is not supported by PrimitiveBatch.");
			}
			this.hasBegun = true;
			this.lastUsedSamplerState = st;
			if (st != null)
			{
				this.device.SamplerStates[0] = st;
			}
			this.primitiveType = primitiveType;
			this.numVertsPerPrimitive = PrimitiveBatch.NumVertsPerPrimitive(primitiveType);
			// Texture changes also apply the effect; do not apply it twice at Begin.
			bool switched = !ReferenceEquals(this.texture?.Texture, texture?.Texture);
			this.Texture = texture;
			this.mHasTransform = transform.HasValue;
			this.OffsetX = offsetX;
			this.OffsetY = offsetY;
			if (transform != null)
			{
				this.Transform = transform.Value;
			}
			else
			{
				this.Transform = Matrix.Identity;
			}
			if (!switched) this.ApplyCurrentSpriteEffect();
		}

		
		private void Reserve(int vertexCount, int indexCount)
		{
			if (!this.hasBegun) throw new InvalidOperationException("Begin must precede geometry.");
			if (positionInBuffer > VerticesLength - vertexCount || positionInIndexBuffer > indices.Length - indexCount)
				Flush();
		}

		public void AddTriVertices(TriVertex[,] vertices, int triangleCount, Color? theColor, Image atlas = null)
		{
			int w = atlas?.GetWidth() ?? 0, h = atlas?.GetHeight() ?? 0;
			int tw = atlas?.Texture.Width ?? 1, th = atlas?.Texture.Height ?? 1;
			for (int i = 0; i < triangleCount; i++)
			{
				Reserve(3, 3);
				for (int j = 0; j < 3; j++)
				{
					// Offset/transform a local copy. The source vertex may be reused by a trail.
					var v = vertices[i, j].mVert;
					if (atlas != null)
					{
						v.TextureCoordinate.X = (v.TextureCoordinate.X * w + atlas.mS) / tw;
						v.TextureCoordinate.Y = (v.TextureCoordinate.Y * h + atlas.mT) / th;
					}
					if (theColor.HasValue) v.Color = theColor.Value;
					this.WriteVertex(ref v);
					this.indices[this.positionInIndexBuffer++] = (short)(this.positionInBuffer - 1);
				}
				this.primitiveCount++;
			}
		}

		public void AddVertex(Vector2 vertex, Color color)
		{
			// Solid primitives arrive one vertex at a time.
			if (!hasBegun) throw new InvalidOperationException("Begin must precede geometry.");
			if (positionInBuffer % numVertsPerPrimitive == 0) Reserve(numVertsPerPrimitive, numVertsPerPrimitive);
			vertex.X += (float)this.OffsetX;
			vertex.Y += (float)this.OffsetY;
			if (this.mHasTransform)
			{
				Vector2.Transform(ref vertex, ref this.Transform, out vertex);
			}
			if (this.texture == null)
			{
				this.vertices[this.positionInBuffer].Position = new Vector3(vertex.X, vertex.Y, 0f);
				this.vertices[this.positionInBuffer].Color = color;
			}
			else
			{
				this.texturedVertices[this.positionInBuffer].Position = new Vector3(vertex.X, vertex.Y, 0f);
				this.texturedVertices[this.positionInBuffer].Color = color;
				this.texturedVertices[this.positionInBuffer].TextureCoordinate = Vector2.Zero;
			}
			indices[positionInIndexBuffer++] = (short)positionInBuffer++;
			if (positionInBuffer % numVertsPerPrimitive == 0) primitiveCount++;
		}

		
		public void AddVertex(ref VertexPositionColorTexture vertex)
		{
			Reserve(1, 0);
			WriteVertex(ref vertex);
		}

		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
		private void WriteVertex(ref VertexPositionColorTexture vertex)
		{
			vertex.Position.X = vertex.Position.X + (float)this.OffsetX;
			vertex.Position.Y = vertex.Position.Y + (float)this.OffsetY;
			if (this.mHasTransform)
			{
				if (this.mAffine2DTransform)
				{
					float x = vertex.Position.X;
					float y = vertex.Position.Y;
					vertex.Position.X = x * this.Transform.M11 + y * this.Transform.M21 + this.Transform.M41;
					vertex.Position.Y = x * this.Transform.M12 + y * this.Transform.M22 + this.Transform.M42;
					vertex.Position.Z = 0f;
				}
				else
				{
					Vector3.Transform(ref vertex.Position, ref this.Transform, out vertex.Position);
				}
			}
			vertex.Position.X = vertex.Position.X - 0.5f;
			vertex.Position.Y = vertex.Position.Y - 0.5f;
			if (this.texture == null)
			{
				this.vertices[this.positionInBuffer].Position = vertex.Position;
				this.vertices[this.positionInBuffer].Color = vertex.Color;
			}
			else
			{
				this.texturedVertices[this.positionInBuffer] = vertex;
			}
			this.positionInBuffer++;
		}

		private int VerticesLength
		{
			get
			{
				if (this.texture != null)
				{
					return this.texturedVertices.Length;
				}
				return this.vertices.Length;
			}
		}

		
		public void End()
		{
			if (!this.hasBegun)
			{
				throw new InvalidOperationException("Begin must be called before End can be called.");
			}
			this.Flush();
			this.hasBegun = false;
		}

		
		internal void Flush()
		{
			if (!this.hasBegun)
			{
				throw new InvalidOperationException("Begin must be called before Flush can be called.");
			}
			if (this.positionInBuffer == 0)
			{
				return;
			}
			if (this.primitiveCount == 0)
			{
				positionInBuffer = positionInIndexBuffer = 0;
				return;
			}
			if (this.texture == null)
			{
				this.device.DrawUserIndexedPrimitives<VertexPositionColor>(this.primitiveType, this.vertices, 0, this.positionInBuffer, this.indices, 0, this.primitiveCount);
			}
			else
			{
				this.device.DrawUserIndexedPrimitives<VertexPositionColorTexture>(this.primitiveType, this.texturedVertices, 0, this.positionInBuffer, this.indices, 0, this.primitiveCount);
			}
			this.positionInBuffer = 0;
			this.positionInIndexBuffer = 0;
			this.primitiveCount = 0;
		}

		public bool HasBegun
		{
			get
			{
				return this.hasBegun;
			}
		}

		public Image Texture
		{
			get
			{
				return this.texture;
			}
			set
			{
				if (this.texture == null && value == null)
				{
					return;
				}
				if (this.texture != null && value != null && this.texture.Texture == value.Texture)
				{
					return;
				}
				this.Flush();
				this.texture = value;
				if (this.texture != null)
				{
					this.basicEffect.TextureEnabled = true;
					this.basicEffect.Texture = this.texture.Texture;
				}
				else
				{
					this.basicEffect.TextureEnabled = false;
					this.basicEffect.Texture = null;
				}
				this.ApplyCurrentSpriteEffect();
			}
		}

		/// <summary>
		/// MOD 重动画/精灵 GPU 颜色覆盖：0=原贴图，1=纯指定色；alpha 轮廓始终取自原贴图，不读回/替换纹理。
		/// 仅改变着色器参数；普通绘制完全不进入该路径。切换状态时先 Flush，保证先前顶点用原 Effect 提交。
		/// </summary>
		private void ApplyModRecolor(bool enabled, Color color, float strength)
		{
			if (this.modRecolorEffect == null) enabled = false;
			strength = Math.Max(0f, Math.Min(1f, strength));
			if (this.modRecolorActive == enabled && (!enabled || (this.modRecolorColor == color && this.modRecolorStrength == strength))) return;
			if (this.positionInBuffer > 0) this.Flush();
			this.modRecolorActive = enabled;
			this.modRecolorColor = color;
			this.modRecolorStrength = strength;
			if (this.hasBegun && this.texture != null) this.ApplyCurrentSpriteEffect();
		}

		private void ApplyCurrentSpriteEffect()
		{
			if (this.modRecolorActive && this.modRecolorEffect != null)
			{
				EffectParameter textureParam = this.modRecolorEffect.Parameters["RecolorSampler"];
				if (textureParam != null) textureParam.SetValue(this.texture != null ? this.texture.Texture : null);
				EffectParameter colorParam = this.modRecolorEffect.Parameters["RecolorColor"];
				if (colorParam != null) colorParam.SetValue(new Vector3(this.modRecolorColor.R / 255f, this.modRecolorColor.G / 255f, this.modRecolorColor.B / 255f));
				EffectParameter strengthParam = this.modRecolorEffect.Parameters["RecolorStrength"];
				if (strengthParam != null) strengthParam.SetValue(this.modRecolorStrength);
				EffectParameter matrixParam = this.modRecolorEffect.Parameters["RecolorWorldViewProjection"];
				if (matrixParam != null) matrixParam.SetValue(this.basicEffect.World * this.basicEffect.View * this.basicEffect.Projection);
				this.modRecolorEffect.CurrentTechnique.Passes[0].Apply();
				return;
			}
			this.basicEffect.CurrentTechnique.Passes[0].Apply();
		}

		
		private static int NumVertsPerPrimitive(PrimitiveType primitive)
		{
			switch (primitive)
			{
			case PrimitiveType.TriangleList:
				return 3;
			case PrimitiveType.LineList:
				return 2;
			}
			throw new InvalidOperationException("primitive is not valid");
		}

		private const float farZPlane = 1f;

		private VertexPositionColor[] vertices = new VertexPositionColor[1024];

		private const int TexturedVertexCapacity = 16384;
		private VertexPositionColorTexture[] texturedVertices = new VertexPositionColorTexture[TexturedVertexCapacity];

		// A textured quad uses four vertices but six indices. Do not force a
		// mid-stream upload when there is still room in the vertex array.
		private short[] indices = new short[TexturedVertexCapacity / 4 * 6];

		private int positionInBuffer;

		private int positionInIndexBuffer;

		public int primitiveCount;

		private BasicEffect basicEffect;

		private GraphicsDevice device;

		private PrimitiveType primitiveType;

		private int numVertsPerPrimitive;
		
		private bool hasBegun;
		
		private bool isDisposed;
		
		private Image texture;
		
		public int OffsetX;
		
		public int OffsetY;
		
		public Matrix Transform;
		
		private int screenWidth;
		
		private int screenHeight;

		private int screenScaleVersion = -1;
		
		private bool mHasTransform = true;

		private bool mAffine2DTransform;

		private Effect modRecolorEffect;
		private string modRecolorLoadError = string.Empty;
		private bool modRecolorActive;
		private Color modRecolorColor = Color.White;
		private float modRecolorStrength;
		internal bool ModRecolorAvailable
		{
			get
			{
				return this.modRecolorEffect != null
					&& this.modRecolorEffect.Parameters["RecolorSampler"] != null
					&& this.modRecolorEffect.Parameters["RecolorColor"] != null
					&& this.modRecolorEffect.Parameters["RecolorStrength"] != null
					&& this.modRecolorEffect.Parameters["RecolorWorldViewProjection"] != null;
			}
		}

		internal string ModRecolorDiagnostic
		{
			get
			{
				if (this.modRecolorEffect == null) return "effect=null device=" + (this.device != null ? this.device.GetType().FullName : "null") + " error=" + this.modRecolorLoadError;
				string names = string.Empty;
				foreach (EffectParameter p in this.modRecolorEffect.Parameters) names += p.Name + ",";
				return "effect=ok device=" + this.device.GetType().FullName + " parameters=" + names;
			}
		}
		
		private SamplerState lastUsedSamplerState;
		
		private VertexPositionColorTexture vertex;

		private Matrix t;
	
		private RasterizerState rasterizerState = new RasterizerState
		{
			CullMode = CullMode.None
		};
	}
}
