using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Sexy
{
	/// <summary>Engine-internal custom font renderer seam. Public MOD code reaches this only through ModFontRegistry / ModDrawApi / ReanimFrame.FontId.</summary>
	internal interface IModFontRenderer : System.IDisposable
	{
		Vector2 MeasureString(string theText, float theScaleX, float theScaleY);
		void DrawString(Graphics g, int theX, int theY, string theText, Color theColor, float theScaleX, float theScaleY);
		/// <summary>Draws into an already-open UI batch that owns clipping and transform state.</summary>
		void DrawString(SpriteBatch batch, int theX, int theY, string theText, Color theColor, float theScaleX, float theScaleY);
		float GetLineHeight(float theScaleY);
		int GetAscent(float theScaleY);
	}
}
