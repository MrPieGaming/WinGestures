$src = @'
using System; using System.Drawing; using System.Windows.Forms; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic; using System.Diagnostics;
public class Probe {
  [DllImport("user32.dll")] static extern IntPtr SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr th);
  [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr th);
  [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr th, ref TP p);
  [DllImport("dwmapi.dll")] static extern int DwmFlush();
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
  [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint k, byte a, uint f);
  public struct RECT { public int L,T,R,B; public RECT(int l,int t,int r,int b){L=l;T=t;R=r;B=b;} }
  [StructLayout(LayoutKind.Sequential)] public struct TP { public uint flags; public RECT dest; public RECT src; public byte opacity; public int visible; public int srcClientOnly; }
  class Host : Form {
    int ex; public Host(int exStyle){ ex=exStyle; FormBorderStyle=FormBorderStyle.None; ShowInTaskbar=false; StartPosition=FormStartPosition.Manual; TopMost=true; BackColor=Color.Black; }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams { get { var cp=base.CreateParams; cp.ExStyle |= ex; return cp; } }
  }
  static double Diff(Bitmap a, Bitmap b){ int n=0,c=0; for(int y=0;y<a.Height;y+=2) for(int x=0;x<a.Width;x+=2){ n++; var p=a.GetPixel(x,y); var q=b.GetPixel(x,y); if(Math.Abs(p.R-q.R)+Math.Abs(p.G-q.G)+Math.Abs(p.B-q.B)>6) c++; } return (double)c/n; }
  static Bitmap Grab(Rectangle r){ var b=new Bitmap(r.Width,r.Height); using(var g=Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size, CopyPixelOperation.SourceCopy); return b; }
  public static List<string> Run(){
    var log=new List<string>();
    SetProcessDpiAwarenessContext(new IntPtr(-4));
    IntPtr prog=FindWindow("Progman", null); RECT pr; GetWindowRect(prog,out pr);
    log.Add("Progman rect "+pr.L+","+pr.T+","+pr.R+","+pr.B);
    var wa=Screen.PrimaryScreen.WorkingArea;
    int W=640,H=180;
    var host=new Host(0x80|0x08000000|0x20|0x80000); // toolwindow, noactivate, transparent, layered
    host.Bounds=new Rectangle(wa.Right-W-8, wa.Bottom-H-8, W, H);
    host.Show(); SetLayeredWindowAttributes(host.Handle,0,255,2);
    IntPtr th, th2; int hr=DwmRegisterThumbnail(host.Handle, prog, out th); log.Add("DwmRegisterThumbnail hr=0x"+hr.ToString("X"));
    hr=DwmRegisterThumbnail(host.Handle, prog, out th2);
    int mw=(pr.R-pr.L)/2, mh=pr.B-pr.T;
    var p=new TP{ flags=0x1|0x2|0x4|0x8|0x10, dest=new RECT(0,0,W/2,H), src=new RECT(mw/2-160, mh/2-90, mw/2+160, mh/2+90), opacity=255, visible=1, srcClientOnly=0 };
    hr=DwmUpdateThumbnailProperties(th, ref p); log.Add("Update hr=0x"+hr.ToString("X"));
    var p2=new TP{ flags=0x1|0x2|0x4|0x8|0x10, dest=new RECT(W/2,0,W,H), src=new RECT(mw+mw/2-160, mh/2-90, mw+mw/2+160, mh/2+90), opacity=255, visible=1, srcClientOnly=0 };
    hr=DwmUpdateThumbnailProperties(th2, ref p2); log.Add("Update2 hr=0x"+hr.ToString("X"));
    for(int i=0;i<10;i++){ Application.DoEvents(); DwmFlush(); }
    var left=new Rectangle(host.Left+8, host.Top+8, W/2-16, H-16); var right=new Rectangle(host.Left+W/2+8, host.Top+8, W/2-16, H-16);
    Action<string> sample = (tag)=>{
      double dl=0, dr=0; var l0=Grab(left); var r0=Grab(right);
      for(int k=0;k<3;k++){ var sw=Stopwatch.StartNew(); while(sw.ElapsedMilliseconds<700){ Application.DoEvents(); DwmFlush(); }
        var l1=Grab(left); var r1=Grab(right); dl=Math.Max(dl,Diff(l0,l1)); dr=Math.Max(dr,Diff(r0,r1)); l0=l1; r0=r1; }
      log.Add(string.Format("{0}: left(video wallpaper) changed {1:F3}, right(scene wallpaper) changed {2:F3}", tag, dl, dr));
    };
    var s0=Grab(host.Bounds); s0.Save(System.IO.Path.Combine(System.IO.Path.GetTempPath(),"wethumb2.png"));
    sample("thumbnail of Progman, no overlay");
    // full-screen click-through tool window, nearly invisible, never activated: does WE pause?
    var ov=new Host(0x80|0x08000000|0x20|0x80000);
    ov.Bounds=Screen.PrimaryScreen.Bounds; ov.Show(); SetLayeredWindowAttributes(ov.Handle,0,1,2);
    SetWindowPos(host.Handle, new IntPtr(-1), 0,0,0,0, 0x1|0x2|0x10); // topmost, no move/size, no activate
    sample("with full-screen topmost click-through tool window (alpha 1/255)");
    ov.Close();
    DwmUnregisterThumbnail(th); DwmUnregisterThumbnail(th2); host.Close();
    return log;
  }
}
'@
Add-Type -TypeDefinition $src -ReferencedAssemblies System.Windows.Forms, System.Drawing
[Probe]::Run()
