
using Microsoft.Xna.Framework;


namespace Sexy {
    public class ScreenScales {

        public ScreenScales() 
        {
        }

        public void Init(int screenWidth, int screenHeight, int virtualWidth, int virtualHeight) 
        {
            this.DestWidth = screenWidth;
            this.DestHeight = screenHeight;
            this.mWidth = virtualWidth;
            this.mHeight = virtualHeight;
        }

        public TPointFloat ScaleRatio
        {
            get
            {
                return new TPointFloat(ScaleRatioX, ScaleRatioY);
            }
        }

        public float ScaleRatioX
        {
            get
            {
                return ((float)this.DestWidth) / this.mWidth;
            }
        }
        public float ScaleRatioY
        {
            get
            {
                return ((float)this.DestHeight) / this.mHeight;
            }
        }

        public int DestWidth;
        public int DestHeight;
        public int mWidth;
        public int mHeight;

        public void Scale(ref TRect inRect) 
        {
            inRect.mX = (int)(ScaleRatioX * inRect.mX);
            inRect.mY = (int)(ScaleRatioY * inRect.mY);
            inRect.mWidth = (int)(ScaleRatioX * inRect.mWidth);
            inRect.mHeight = (int)(ScaleRatioY * inRect.mHeight);
        }
        public TRect Scale(TRect inRect)
        {
            this.Scale(ref inRect);
            return inRect;
        }

        public Matrix ScaleMatrix 
        {
            get 
            {
                return Matrix.CreateScale(ScaleRatioX, ScaleRatioY, 1.0f);
            }
        }

    
    }
}