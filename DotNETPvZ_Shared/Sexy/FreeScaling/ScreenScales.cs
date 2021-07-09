
using Microsoft.Xna.Framework;


namespace Sexy {
    public class ScreenScales {

        public ScreenScales() 
        {
        }

        public void Init(int screenWidth, int screenHeight, int virtualWidth, int virtualHeight) 
        {
            int W, H;
            if ((screenHeight * virtualWidth) >= (screenWidth * virtualHeight))
            {
                W = screenWidth;
                H = (int)(virtualHeight * screenWidth / virtualWidth);
                mTransY = (screenHeight - H) / 2;
                mScaleFactor = (float)(W) / virtualWidth;
            }
            else
            {
                W = (int)(virtualWidth * screenHeight / virtualHeight);
                H = screenHeight;
                mTransX = (screenWidth - W) / 2;
                mScaleFactor = (float)(H) / virtualHeight;
            }
        }
        public void Init(int screenWidth, int screenHeight, int virtualWidth, int virtualHeight, int transX, int transY)
        {
            mScaleFactor = MathHelper.Min((float)(screenHeight) / virtualHeight, (float)(screenWidth) / virtualWidth);
            mTransX = transX;
            mTransY = transY;
        }

        public float TranslationX
        {
            get
            {
                return mTransX;
            }
        }

        public float TranslationY
        {
            get
            {
                return mTransY;
            }
        }

        public float ScaleRatioMin
        {
            get
            {
                return mScaleFactor;
            }
        }

        public int mTransX = 0;
        public int mTransY = 0;
        public float mScaleFactor = 1.0f;

        public void Scale(ref TRect inRect) 
        {
            inRect.mX = (int)(ScaleRatioMin * inRect.mX + TranslationX);
            inRect.mY = (int)(ScaleRatioMin * inRect.mY + TranslationY);
            inRect.mWidth = (int)(ScaleRatioMin * inRect.mWidth);
            inRect.mHeight = (int)(ScaleRatioMin * inRect.mHeight);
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
                return Matrix.CreateScale(ScaleRatioMin, ScaleRatioMin, 1.0f)//;
                    * Matrix.CreateTranslation(TranslationX, TranslationY, 0.0f);
            }
        }

        public Matrix TranslationMatrix
        {
            get
            {
                return Matrix.CreateTranslation(TranslationX, TranslationY, 0.0f);
            }
        }


    }
}