using System;
using Sexy;

namespace DotNETPvZ
{
    public static class Program
    {
        [STAThread]
        static void Main()
        {
            var game = new Sexy.Main();
            game.Run();
        }
    }
}
