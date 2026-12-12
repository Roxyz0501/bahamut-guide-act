using BahamutGuide;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    private static void GuideRegressionTests()
    {
        var state = new ArenaState();
        state.Observe("[00:00:00.000]  14:40000001:Bahamut:26e6:cast", 0);
        Check(state.Phase == 7, "long ACT cast layout");
        foreach (string line in new[] {
            "27|time|A|name|0|0|00280", "1B:100000000:member:0:0:0028:", "27|time||name|0|0|0028|",
            "27|time|3|name|0|0028", "1B:3x:member:0:0:0028", "20|time|source", "14:26E",
            "21|time|40000010|Boss|26E7x|", "22|time|id|name|1000026E7|", "14:1:x:zzzz:"
        }) state.Observe(line, 1);
        Check(state.Phase == 7 && state.Targets(1).Length == 0, "malformed IDs, icons, casts and truncated rows ignored");
        state.Observe("27|time| 00aB |P|0|0|0028", 10);
        var first = state.Targets(11);
        state.Observe("21|time|40000010|Boss|1234|cast|" + new string('x', 4000), 12);
        Check(first.Single() == 0xab && ReferenceEquals(first, state.Targets(13)), "network action is not a wipe");
        state.Observe("1B:FFFFFFFF:member:0:0:0028:", 50);
        var wave = state.Targets(51);
        Check(first.Length == 1 && wave.SequenceEqual(new uint[]{0xab, uint.MaxValue}), "old UI snapshot survives log change");
        state.Observe("27|time|02|P|0|0|0028|", 1810);
        Check(ReferenceEquals(wave, state.Targets(1811)), "next group does not invalidate current targets");
        state.Observe("16:40000010:Boss: 26d9 :hit", 1812);
        Check(state.Targets(1813).Single() == 2 && wave.Length == 2, "wave switch publishes a new snapshot");
        Check(state.Targets(13809).Length == 1 && state.Targets(13810).Length == 0, "exact expiry boundary");
        state.Observe("21:80000000:4000000F:", 14000);
        Check(state.Phase == 0, "ACT wipe");
        state.Observe("14:26E7", 14001);
        Check(state.Phase == 8, "short ACT cast ending at ability");

        var settings = Setup("map-frame");
        var actors = new List<MapActor> { new MapActor { Id=3, X=4, Y=6, Name="A", Party=true } };
        var moved = new List<MapActor> { new MapActor { Id=3, X=4.001, Y=6, Name="A", Party=true } };
        var empty = Array.Empty<uint>();
        var normal = new MapFrame(settings, actors, empty, 7);
        Check(normal.Matches(new MapFrame(settings, moved, empty, 7)), "ordinary subpixel movement reuses frame");
        var marked = new MapFrame(settings, actors, new uint[]{3}, 7);
        Check(!marked.Matches(new MapFrame(settings, moved, new uint[]{3}, 7)), "precise shaker movement invalidates frame");
        moved[0].X=4;
        Check(marked.Matches(new MapFrame(settings, moved, new uint[]{3}, 7)), "identical live frame reused");
        moved[0].Dead=true;
        Check(!marked.Matches(new MapFrame(settings, moved, new uint[]{3}, 7)), "death invalidates warning ring");
        moved[0].Dead=false; moved[0].Party=false;
        Check(!normal.Matches(new MapFrame(settings, moved, empty, 7)), "party membership invalidates frame");
        Check(!normal.Matches(marked) && !normal.Matches(new MapFrame(settings, actors, empty, 8)) &&
            !normal.Matches(new MapFrame(settings)), "markers, phase and sample transitions redraw");
        var route = OctetRoute.From(new List<MapActor> {
            new MapActor{Kind=0x1FE8,Y=-24}, new MapActor{Kind=0x1FE1,Y=24}, new MapActor{Kind=0x1FDF,X=24} });
        Check(!new MapFrame(settings,actors,empty,8,route).Matches(new MapFrame(settings,actors,empty,8)), "octet route expiry redraws");
        MapPreviewLifecycle(settings);
        GroupPreviewCache();
    }

    private static void MapPreviewLifecycle(PluginSettings settings)
    {
        settings.MapX=settings.MapY=-30000;
        var fields=BindingFlags.Instance | BindingFlags.NonPublic;
        var map = new LiveMap(settings);
        var window = (PreviewWindow)typeof(LiveMap).GetField("overlay",fields).GetValue(map);
        var handle = new WindowInteropHelper(window);
        var image = typeof(LiveMap).GetField("image",fields);
        try
        {
            Check(handle.Handle==IntPtr.Zero, "disabled map has no visible window");
            map.Preview=true; map.Configure();
            var original=handle.Handle;
            var frame=(BitmapSource)image.GetValue(map);
            Check(original!=IntPtr.Zero && frame!=null, "sample created outside ACT");
            settings.MapX+=4; settings.MapLocked=false;
            for(int i=0;i<10;i++)map.Configure();
            Check(ReferenceEquals(frame,image.GetValue(map)) && original==handle.Handle && window.Left==settings.MapX,
                "sample position and lock update without rendering or recreating the handle");
            settings.MapCones=false; map.Configure();
            var changed=image.GetValue(map);
            Check(changed!=null && !ReferenceEquals(frame,changed), "sample cones setting redraws");
            settings.HostedLanguage="ko"; map.Configure();
            Check(!ReferenceEquals(changed,image.GetValue(map)), "sample language redraws");
            settings.MapSize=420; map.Configure();
            Check(((BitmapSource)image.GetValue(map)).PixelWidth==420, "sample resizes immediately");
            map.Preview=false; map.Configure();
            Check(window.Opacity==0 && image.GetValue(map)==null && original==handle.Handle, "hidden map releases its frame");
            map.Preview=true; map.Configure();
            Check(original==handle.Handle && window.Opacity==1, "sample reuses the same handle");
        }
        finally { map.Dispose(); }
        map.Configure(); map.Dispose();
        Check(image.GetValue(map)==null && !window.IsVisible, "disposed map cannot be revived");
    }

    private static void GroupPreviewCache()
    {
        var s=Setup("group-preview");
        string dir=Path.GetDirectoryName(s.SourcePath), image=Path.Combine(dir,"quote.png");
        File.WriteAllText(s.SourcePath, Fixture);
        using(var png=new Bitmap(64,32))png.Save(image, ImageFormat.Png);
        var doc=new GuideDocument(s.SourcePath);
        var group=doc.Groups.Single(g=>g.Id=="NaelQuotes");
        var setting=doc.Setting(s,group);
        using(var renderer=new GroupPreview())
        {
            renderer.Hide();
            Func<BitmapSource> draw=()=>renderer.Render(doc,group,setting,0,s.SourcePath,"");
            var first=draw();
            setting.X+=100;setting.Enabled=false;
            Check(ReferenceEquals(first,draw()), "position and enablement preserve composite");
            setting.Zoom=2;
            var resized=draw();
            Check(resized.PixelWidth>first.PixelWidth, "zoom invalidates composite");
            using(var png=new Bitmap(90,48))png.Save(image,ImageFormat.Png);
            File.SetLastWriteTimeUtc(image,DateTime.UtcNow.AddMinutes(-1));
            var replaced=draw();
            Check(replaced.PixelWidth>resized.PixelWidth, "same-path image replacement is detected");
            renderer.Clear();
            Check(!ReferenceEquals(replaced,draw()), "clearing the source drops the rendered frame");
            File.Move(image, image+".missing");
            Throws(()=>draw(),"missing preview file does not return old pixels");
            foreach(var n in doc.Groups[0].Notices)
            {
                using(var png=new Bitmap(32,32))
                using(var graphics=Graphics.FromImage(png))
                {
                    graphics.Clear(n.Get("image").Contains("_円") ? Color.Red : Color.Blue);
                    png.Save(Path.Combine(dir,n.Get("image")),ImageFormat.Png);
                }
            }
            var dragons=doc.Groups[0];
            var a=renderer.Render(doc,dragons,setting,0,s.SourcePath,"");
            Check(Pixel(a,10,10)==Color.Red.ToArgb() && Pixel(a,110,110)==Color.Blue.ToArgb(),
                "layer pixels survive reuse of the small-image buffer");
            var b=renderer.Render(doc,dragons,setting,1,s.SourcePath,"");
            Check(!ReferenceEquals(a,b) && ReferenceEquals(b,renderer.Render(doc,dragons,setting,1,s.SourcePath,"")),
                "dragon sample variant invalidates only once");
            using(var bmp=new Bitmap(256,256))bmp.Save(image,ImageFormat.Bmp);
            Check(new FileInfo(image).Length>65536 && draw().PixelWidth==262, "larger images use the bounded file stream");
        }
        var source=new GuideSession(s);
        source.CheckSource(s.SourcePath);
        Throws(()=>source.CheckSource(s.SourcePath+".missing"), "failed review is rejected");
        Throws(()=>source.AcceptSource(), "failed review cannot leave an older candidate ready for import");
    }
}
