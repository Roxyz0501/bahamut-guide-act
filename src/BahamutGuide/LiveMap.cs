using Advanced_Combat_Tracker;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace BahamutGuide
{
    internal sealed class LiveMap : IDisposable
    {
        private readonly PluginSettings settings;
        private readonly ArenaFeed feed=new ArenaFeed();
        private readonly ArenaState state=new ArenaState();
        private readonly object gate=new object();
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly Timer timer=new Timer();
        private readonly PreviewWindow overlay=new PreviewWindow();
        private bool listening,active,closed,visible;
        internal bool Preview;
        private MapFrame rendered;
        private OctetRoute route;
        private long routeUntil;
        private BitmapSource image;
        internal LiveMap(PluginSettings settings)
        {
            this.settings=settings;
            overlay.Moved+=(x,y)=>{lock(settings){settings.MapX=x;settings.MapY=y;}};
            timer.Tick+=(s,e)=>Tick();
            Configure();
        }
        internal void Configure()
        {
            if(closed)return;
            bool want=settings.MapEnabled && ActGlobals.oFormActMain!=null;
            if(listening!=want)
            {
                if(want) ActGlobals.oFormActMain.OnLogLineRead+=Log;
                else ActGlobals.oFormActMain.OnLogLineRead-=Log;
                listening=want;
            }
            timer.Enabled=want;
            Tick(true);
        }
        private void Log(bool import,LogLineEventArgs e)
        {
            if(import || e==null)return;
            lock(gate)
            {
                if(!active || closed)return;
                var raw=e.originalLogLine;
                if(raw!=null && raw.Length>2 && raw[2]=='|') state.Observe(raw,clock.ElapsedMilliseconds);
                else state.Observe(e.logLine,clock.ElapsedMilliseconds);
            }
        }
        private void Deactivate()
        {
            lock(gate)
            {
                if(!active)return;
                active=false;
                state.Reset();
            }
        }
        private void Tick(bool configure=false)
        {
            if(closed)return;
            try
            {
                bool arena=listening && feed.InArena();
                timer.Interval=arena?250:2000;
                if(!arena)
                {
                    Deactivate();
                    route=null;
                    if(!Preview){Hide();return;}
                }
                var frame = arena ? ReadFrame() : new MapFrame(settings);
                if(arena && frame.Actors.Count==0){Hide();return;}
                if(image==null || !rendered.Matches(frame))
                {
                    image=frame.Draw();
                    rendered=frame;
                }
                else if(!configure)return;
                // Drag, reset and click-through settings do not change the pixels.
                overlay.Present(image,settings.MapX,settings.MapY,true,settings.MapLocked);
                visible=true;
            }
            catch {Deactivate();Hide();timer.Interval=2000;}
        }
        private MapFrame ReadFrame()
        {
            int phase;uint[] targets;
            lock(gate)
            {
                active=true;
                phase=state.Phase;
                targets=state.Targets(clock.ElapsedMilliseconds);
            }
            var actors=feed.Read(targets);
            // At duty entry the two inactive bosses share Twintania's spawn coordinates.
            if(phase==0 && actors.Exists(a=>a.Kind==0x1FDF && Math.Abs(a.X)<0.1 && Math.Abs(a.Y+15)<0.1))
                actors.RemoveAll(a=>(a.Kind==0x1FE1 || a.Kind==0x1FE8) && Math.Abs(a.X)<0.1 && Math.Abs(a.Y+15)<0.1);
            for(int i=actors.Count-1;i>=0;i--)
                if(!actors[i].VisibleIn(phase) && Array.IndexOf(targets,actors[i].Id)<0)actors.RemoveAt(i);
            if(phase!=8)route=null;
            else if(route==null)
            {
                route=OctetRoute.From(actors);
                if(route!=null)routeUntil=clock.ElapsedMilliseconds+38000;
            }
            var shownRoute=clock.ElapsedMilliseconds<routeUntil?route:null;
            return new MapFrame(settings,actors,targets,phase,shownRoute);
        }
        private void Hide(){if(visible)overlay.Present(null,0,0,false,true);visible=false;rendered=default;image=null;}
        public void Dispose()
        {
            lock(gate){if(closed)return;closed=true;active=false;state.Reset();}
            if(listening)ActGlobals.oFormActMain.OnLogLineRead-=Log;
            listening=false;
            timer.Stop();timer.Dispose();overlay.Close();
            rendered=default;image=null;route=null;
        }
    }

    // ArenaFeed returns a fresh list and ArenaState publishes immutable target snapshots.
    // Retain only the last rendered frame, without formatting actor data into strings.
    internal readonly struct MapFrame
    {
        internal readonly List<MapActor> Actors;
        private readonly uint[] targets;
        private readonly int phase, size;
        private readonly string language;
        private readonly bool cones, sample;
        private readonly OctetRoute route;

        internal MapFrame(PluginSettings settings) : this(settings,null,Array.Empty<uint>(),7) { }
        internal MapFrame(PluginSettings settings, List<MapActor> actors, uint[] targets, int phase, OctetRoute route=null)
        {
            Actors=actors;
            this.targets=targets;
            this.phase=phase;
            this.route=route;
            sample=actors==null;
            language=settings.EffectiveLanguage;
            cones=settings.MapCones;
            size=Math.Max(180,Math.Min(640,settings.MapSize));
        }
        internal bool Matches(MapFrame other)
        {
            if(sample!=other.sample || language!=other.language || size!=other.size || cones!=other.cones)return false;
            if(sample)return true;
            if(phase!=other.phase || route!=other.route || Actors.Count!=other.Actors.Count || targets.Length!=other.targets.Length)return false;
            for(int i=0;i<targets.Length;i++)
                if(targets[i]!=other.targets[i])return false;
            for(int i=0;i<Actors.Count;i++)
            {
                var a=Actors[i];var b=other.Actors[i];
                if(a.Id!=b.Id || a.Kind!=b.Kind || a.Name!=b.Name || a.Self!=b.Self || a.Party!=b.Party || a.Dead!=b.Dead)return false;
                // A subpixel move can cross a cone boundary. Keep full precision during Earthshakers.
                if(targets.Length!=0)
                {
                    if(a.X!=b.X || a.Y!=b.Y)return false;
                }
                else if(Math.Round(a.X*5)!=Math.Round(b.X*5) || Math.Round(a.Y*5)!=Math.Round(b.Y*5))return false;
            }
            return true;
        }
        internal BitmapSource Draw()
        {
            if(!sample)return ArenaDrawing.Render(Actors,targets,phase,cones,language,size,route);
            var example=new List<MapActor>(4)
            {
                new MapActor{Id=1,Kind=0x1FE8,Name="Bahamut",X=0,Y=0},
                new MapActor{Id=2,Name="Ally A",X=12,Y=6},
                new MapActor{Id=3,Name="Ally B",X=-8,Y=-12},
                new MapActor{Id=4,Self=true,Name=Localization.Get(language,"MapYou"),X=8,Y=10}
            };
            return ArenaDrawing.Render(example,new uint[]{2,3},7,cones,language,size,sample:true);
        }
    }
}
