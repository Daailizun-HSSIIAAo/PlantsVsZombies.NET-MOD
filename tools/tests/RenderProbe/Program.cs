using System;
using System.Reflection;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Sexy;

internal static class Program
{
    static Type TypeOf(string name) => typeof(TRect).Assembly.GetType("Sexy." + name, true);
    static readonly BindingFlags Members = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static void Set(string name, string key, object value) => TypeOf(name).GetField(key, Members).SetValue(null, value);
    static Action ActionFor(object obj, string method, params object[] parameters)
    {
        var args = parameters.Select(x => Expression.Constant(x)).ToArray();
        return Expression.Lambda<Action>(Expression.Call(Expression.Constant(obj), method, null, args)).Compile();
    }

    [STAThread]
    static void Main(string[] args)
    {
        // Create a device without invoking Game.Run, Play, Present or any player code.
        bool baseline = args.Contains("--baseline");
        using var game = new Game();
        using var manager = new GraphicsDeviceManager(game);
        manager.PreferredBackBufferWidth = 800;
        manager.PreferredBackBufferHeight = 480;
        manager.SynchronizeWithVerticalRetrace = false;
        ((IGraphicsDeviceManager)manager).CreateDevice();
        var device = manager.GraphicsDevice;
        Console.WriteLine($"Device={device.Adapter.Description}, {device.PresentationParameters.BackBufferWidth}x{device.PresentationParameters.BackBufferHeight}");
        Set("GraphicsState", "mGraphicsDeviceManager", manager);
        var app = RuntimeHelpers.GetUninitializedObject(TypeOf("SexyAppBase"));
        var scale = new ScreenScales();
        scale.Init(800,480,800,480);
        app.GetType().GetField("mScreenScales").SetValue(app, scale);
        Set("GlobalStaticVars", "gSexyAppBase", app);
        var g = Activator.CreateInstance(TypeOf("Graphics"),true);
        Set("GlobalStaticVars","g",g);
        ActionFor(g,"Init")();
        using var texture = new Texture2D(device, 8,8);
        texture.SetData(Enumerable.Repeat(Color.White,64).ToArray());
        var image = Activator.CreateInstance(TypeOf("Image"), texture);
        using var surface = new RenderTarget2D(device,800,480);
        var pixels = new Color[800*480];
        var begin = ActionFor(g,"BeginFrame");
        var end = ActionFor(g,"EndFrame");
        var clip = ActionFor(g,"HardwareClip");
        var restore = ActionFor(g,"EndHardwareClip");
        var use = ActionFor(g,"BeginPrimitiveBatch",image);
        var batch = TypeOf("Graphics").GetField("primitiveBatch",Members).GetValue(null);
        var draw = ActionFor(batch,"Draw",image,new TRect(0,0,32,32),new TRect(0,0,8,8), Color.Red, false,false);
        var green = ActionFor(batch,"Draw",image,new TRect(42,10,10,10),new TRect(0,0,8,8), Color.Lime, false,false);
        TypeOf("GraphicsState").GetField("mClipRect",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).SetValue(g,new TRect(0,0,16,32));
        void Scene(int n) {
            begin();
            for(int i=0; i<n; ++i){clip();use();draw();restore();}
            use();green();end();
        }
        void Check(int count) {
            device.SetRenderTarget(surface);
            device.Clear(Color.Black);
            var prior=device.Metrics.DrawCount;
            Scene(count);
            var draws=device.Metrics.DrawCount-prior;
            device.SetRenderTarget(null);
            surface.GetData(pixels);
            int red=pixels.Count(p=>p==Color.Red), lime=pixels.Count(p=>p==Color.Lime);
            Console.WriteLine($"clips={count} draws={draws} red={red} green={lime} outside={pixels[12*800+25]}");
            if (pixels[12*800+7]!=Color.Red || pixels[12*800+25]!=Color.Black || pixels[12*800+46]!=Color.Lime)
                {
                if (!baseline) throw new InvalidOperationException("Unexpected clip or restore");
                Console.WriteLine("Baseline clip mismatch");
            }
        }
        Check(1);Check(128);
        device.SetRenderTarget(surface);
        for(int i=0;i<15;i++)Scene(128);
        double[] times=new double[120];
        var initial=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<times.Length;i++) {
            long start=Stopwatch.GetTimestamp();
            Scene(128);
            times[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        long bytes=(GC.GetAllocatedBytesForCurrentThread()-initial)/times.Length;
        Array.Sort(times);
        Console.WriteLine($"128 clips CPU submission median={times[60]:F5} p95={times[114]:F5} bytes={bytes}");
        device.SetRenderTarget(null);
        if (baseline) return;
        Check(2730); Check(2731); Check(10000);
        // A repeated rectangle alone cannot detect a dropped quad right at a flush.
        // Paint a unique color immediately before and after the 16384-index boundary.
        device.SetRenderTarget(surface);
        device.Clear(Color.Black);
        begin();
        use();
        for (int i=0; i<2729; i++) draw();
        green();
        var blue = ActionFor(batch,"Draw",image,new TRect(64,10,10,10),new TRect(0,0,8,8), Color.Blue, false,false);
        blue();
        end();
        device.SetRenderTarget(null);
        surface.GetData(pixels);
        if(pixels[13*800+46]!=Color.Lime || pixels[13*800+69]!=Color.Blue) throw new Exception("Boundary quad dropped");
        Console.WriteLine("PASS adjacent quads on both sides of the index limit");

        // An intersected nested scissor must restore the parent, then normal drawing.
        var field=TypeOf("GraphicsState").GetField("mClipRect",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
        device.SetRenderTarget(surface);
        device.Clear(Color.Black);
        begin();
        field.SetValue(g, new TRect(0,0,50,32));
        clip();
        field.SetValue(g, new TRect(0,0,12,32));
        clip();use();draw();restore();
        use();green();restore();
        use();blue();end();
        device.SetRenderTarget(null);
        surface.GetData(pixels);
        if(pixels[10*800+6]!=Color.Red || pixels[10*800+18]!=Color.Black || pixels[13*800+46]!=Color.Lime ||
            pixels[13*800+51]!=Color.Black || pixels[13*800+69]!=Color.Blue) throw new Exception("Nested clip leak");
        Console.WriteLine("PASS nested clip, parent clip and final restore");
        var tri=new TriVertex[6200,3];
        for(int i=0;i<6200;i++){
            tri[i,0]=new TriVertex(1,1,0,0);tri[i,1]=new TriVertex(10,1,1,0);tri[i,2]=new TriVertex(10,10,1,1);
        }
        device.SetRenderTarget(surface);
        device.Clear(Color.Black);
        begin();use();
        var add=batch.GetType().GetMethod("AddTriVertices");
        if (add.GetParameters().Length==4) add.Invoke(batch,new object[]{tri,6200, Color.Lime,image});
        else add.Invoke(batch,new object[]{tri,6200,Color.Lime});
        end();
        device.SetRenderTarget(null);
        surface.GetData(pixels);
        if(tri[0,0].x!=1 || tri[0,0].color!=Color.White || pixels[3*800+7]!=Color.Lime)
            throw new Exception("Triangle input was modified or missing output");
        Console.WriteLine("PASS 6200 triangles across buffer boundary, source intact");
    }
}
