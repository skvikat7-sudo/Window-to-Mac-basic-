using System.Drawing;
using System.Numerics;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Power;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

// Royal Edition power panel: four equal controls, explicit cancelable confirmation.
public sealed class ShutdownVibeWindow : GlassWindowBase
{
    private readonly ShutdownVibeController _controller = new();
    private readonly Action<CrystalPowerAction> _execute;
    private readonly List<(RectangleF Rect, Action Click)> _buttons = new();
    private int _hover = -1, _pressed = -1;
    private bool _fired;
    private static readonly Color4 Gold = new(0.54f,0.37f,0.13f,1f);
    private static readonly Color4 Ink = new(0.20f,0.19f,0.18f,1f);
    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public ShutdownVibeWindow(GpuDeviceContext gpu, ConfigManager configMgr,
        IDesktopBackdropSource? backdrop, Action<CrystalPowerAction> onExecutePowerAction)
        : base(gpu,configMgr,backdrop,noActivate:false,topMost:true)
    {
        _execute=onExecutePowerAction;
        SetBounds(0,0,720,330);
        KeyPreview=true;
        KeyDown += (_,e) => { if(e.KeyCode==Keys.Escape) CancelAndHide(); };
        Deactivate += (_,__) => CancelAndHide();
        MouseMove += (_,e) => { int hit=Hit(e.Location); if(hit!=_hover){_hover=hit;MarkDirty();} };
        MouseLeave += (_,__) => { _hover=-1;_pressed=-1;MarkDirty(); };
        MouseDown += (_,e) => { if(e.Button==MouseButtons.Left) _pressed=Hit(e.Location); };
        MouseUp += (_,e) =>
        {
            if(e.Button!=MouseButtons.Left) return;
            int hit=Hit(e.Location), pressed=_pressed;_pressed=-1;
            if(hit>=0 && hit==pressed && hit<_buttons.Count){_buttons[hit].Click();MarkDirty();}
        };
    }
    private int Hit(Point p)
    {
        for(int i=0;i<_buttons.Count;i++) if(_buttons[i].Rect.Contains(p.X,p.Y)) return i;
        return -1;
    }
    private void CancelAndHide()
    {
        if(_fired)return;
        _controller.CancelCountdown();
        _pressed=-1;
        HideAnimated(-12f);
    }
    public void ShowForDesktop(Rectangle monitorBounds,int openWindowCount)
    {
        if(Visible && PanelMotion.IsOpenOrOpening){CancelAndHide();return;}
        _controller.Reset((int)Math.Max(1,Environment.TickCount64/60000L),openWindowCount,DateTime.Now.Hour);
        _fired=false;_hover=-1;_pressed=-1;
        int w=Math.Min(720,Math.Max(320,monitorBounds.Width-32));
        SetBounds(monitorBounds.X+(monitorBounds.Width-w)/2,monitorBounds.Y+(monitorBounds.Height-330)/2,w,330);
        ShowAnimated(-16f);Activate();
    }
    protected override bool StepAnimations(float dtSeconds)
    {
        if(_fired || !Visible)return false;
        bool counting=_controller.Phase==ShutdownVibePhase.Countdown;
        var action=_controller.Tick(dtSeconds,false);
        if(action.HasValue)
        {
            _fired=true;var selected=action.Value;
            BeginInvoke(() => { Hide();_execute(selected); });
        }
        return counting;
    }
    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes() => new[]
    {
        new GlassShapeItem { X=4,Y=4,Width=Width-8,Height=Height-8,CornerRadius=32,SquirclePower=3.2f,HoverGlow=0.05f,BevelScale=1.08f }
    };
    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        _buttons.Clear();
        CrystalUIHelpers.FillRoundedRectLinearGradient(d2d,8,8,Width-16,Height-16,30,
            new Color4(1f,0.99f,0.98f,0.94f),new Color4(0.91f,0.87f,0.82f,0.90f));
        CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d,8,8,Width-16,Height-16,30,
            new Color4(1f,1f,1f,1f),new Color4(0.76f,0.55f,0.20f,0.95f),2f);
        float cx=Width*0.5f;
        CrystalUIHelpers.DrawCrystalEmblem(d2d,cx,48,46,Gold);
        CrystalUIHelpers.DrawTextCrisp(d2d,Gpu.DWriteFactory,"Project Crystal",20,77,Width-40,42,30,Ink,FontWeight.SemiBold,TextAlignment.Center);
        CrystalUIHelpers.DrawTextCrisp(d2d,Gpu.DWriteFactory,"W O R K   •   F O C U S   •   A C H I E V E",20,120,Width-40,22,11,Gold,FontWeight.Medium,TextAlignment.Center);
        if(_controller.Phase==ShutdownVibePhase.Countdown)
        {
            string name=_controller.PendingAction switch { CrystalPowerAction.Sleep=>"Sleep",CrystalPowerAction.Restart=>"Restart",CrystalPowerAction.ExitCrystalOnly=>"Exit Crystal",_=>"Shut down" };
            CrystalUIHelpers.DrawTextCrisp(d2d,Gpu.DWriteFactory,$"{name} in {Math.Max(1,(int)MathF.Ceiling(_controller.CountdownRemainingSec))}",20,153,Width-40,42,23,Ink,FontWeight.SemiBold,TextAlignment.Center);
            CrystalUIHelpers.DrawTextCrisp(d2d,Gpu.DWriteFactory,"Save your work before continuing.",20,196,Width-40,24,13,Ink,FontWeight.Normal,TextAlignment.Center);
            var cancel=new RectangleF(cx-90,235,180,50);
            CrystalUIHelpers.DrawRoundedRect(d2d,cancel.X,cancel.Y,cancel.Width,cancel.Height,14,new Color4(1f,1f,1f,1f),Gold,1.5f);
            CrystalUIHelpers.DrawTextCrisp(d2d,Gpu.DWriteFactory,"Cancel",cancel.X,cancel.Y,cancel.Width,cancel.Height,15,Ink,FontWeight.SemiBold,TextAlignment.Center,ParagraphAlignment.Center);
            _buttons.Add((cancel,()=>_controller.CancelCountdown()));
            return;
        }
        var actions=new[]{CrystalPowerAction.Sleep,CrystalPowerAction.Restart,CrystalPowerAction.Shutdown,CrystalPowerAction.ExitCrystalOnly};
        var labels=new[]{"Sleep","Restart","Shut Down","Exit Crystal"};
        float gap=12,w=(Width-64-gap*3)/4;
        for(int i=0;i<4;i++)
        {
            int index=i;var action=actions[i];var r=new RectangleF(32+i*(w+gap),158,w,126);
            bool primary=i==2;
            Color4 top=primary?new Color4(0.93f,0.77f,0.43f,1f):new Color4(1f,1f,1f,0.98f);
            Color4 bottom=primary?new Color4(0.46f,0.29f,0.08f,1f):new Color4(0.92f,0.88f,0.83f,0.95f);
            if(_hover==i) top=new Color4(1f,0.95f,0.82f,1f);
            CrystalUIHelpers.FillRoundedRectLinearGradient(d2d,r.X,r.Y,r.Width,r.Height,21,top,bottom);
            CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d,r.X,r.Y,r.Width,r.Height,21,new Color4(1f,1f,1f,1f),Gold,primary?2f:0.8f);
            float x=r.X+w*0.5f,y=r.Y+47,sz=Math.Min(38,w*0.55f);
            Color4 icon=primary?new Color4(1f,1f,1f,1f):Gold;
            if(i==0)CrystalUIHelpers.DrawMoonIcon(d2d,x,y,sz,icon);
            else if(i==1)CrystalUIHelpers.DrawRefreshIcon(d2d,x,y,sz,icon);
            else if(i==2)CrystalUIHelpers.DrawPowerIcon(d2d,x,y,sz,icon);
            else
            {
                using var brush=d2d.CreateSolidColorBrush(icon);
                float u=sz/24;
                d2d.DrawLine(new Vector2(x-8*u,y-8*u),new Vector2(x-8*u,y+8*u),brush,2*u);
                d2d.DrawLine(new Vector2(x-8*u,y-8*u),new Vector2(x+2*u,y-8*u),brush,2*u);
                d2d.DrawLine(new Vector2(x-8*u,y+8*u),new Vector2(x+2*u,y+8*u),brush,2*u);
                d2d.DrawLine(new Vector2(x-2*u,y),new Vector2(x+9*u,y),brush,2*u);
                d2d.DrawLine(new Vector2(x+4*u,y-5*u),new Vector2(x+9*u,y),brush,2*u);
                d2d.DrawLine(new Vector2(x+4*u,y+5*u),new Vector2(x+9*u,y),brush,2*u);
            }
            CrystalUIHelpers.DrawTextCrisp(d2d,Gpu.DWriteFactory,labels[i],r.X+2,r.Y+84,r.Width-4,29,Math.Min(15,w*0.18f),primary?new Color4(1f,1f,1f,1f):Ink,FontWeight.Medium,TextAlignment.Center,ParagraphAlignment.Center);
            _buttons.Add((r,()=>_controller.StartCountdown(action)));
        }
    }
}
