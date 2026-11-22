$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class YrtMusicOriginalIcon {
 [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
 static GraphicsPath Round(float x,float y,float w,float h,float r){var p=new GraphicsPath();p.AddArc(x,y,r*2,r*2,180,90);p.AddArc(x+w-2*r,y,r*2,r*2,270,90);p.AddArc(x+w-2*r,y+h-2*r,r*2,r*2,0,90);p.AddArc(x,y+h-2*r,r*2,r*2,90,90);p.CloseFigure();return p;}
 static Bitmap Draw(int size){int k=4;var big=new Bitmap(size*k,size*k,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(big)){g.Clear(Color.Transparent);g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(size*k/256f,size*k/256f);using(var p=Round(12,12,232,232,56))using(var fill=new LinearGradientBrush(new PointF(12,12),new PointF(244,244),ColorTranslator.FromHtml("#084F47"),ColorTranslator.FromHtml("#128664"))){g.FillPath(fill,p);using(var edge=new Pen(Color.FromArgb(64,184,242,213),1.5f))g.DrawPath(edge,p);}using(var pen=new Pen(Color.White,17)){pen.StartCap=pen.EndCap=LineCap.Round;pen.LineJoin=LineJoin.Round;g.DrawLines(pen,new[]{new PointF(71,67),new PointF(126,123),new PointF(178,67)});g.DrawLine(pen,126,123,126,183);}var state=g.Save();g.TranslateTransform(108,183);g.RotateTransform(-20);g.FillEllipse(Brushes.White,-26,-17,52,34);g.Restore(state);using(var pen=new Pen(ColorTranslator.FromHtml("#A6E8C8"),7)){pen.StartCap=pen.EndCap=LineCap.Round;g.DrawBezier(pen,167,153,178.3f,164.3f,178.3f,175.7f,167,187);g.DrawBezier(pen,184,140,204,160,204,180,184,200);}}var small=new Bitmap(size,size,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(small)){g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.CompositingQuality=CompositingQuality.HighQuality;g.PixelOffsetMode=PixelOffsetMode.HighQuality;g.DrawImage(big,new Rectangle(0,0,size,size));}big.Dispose();return small;}
 public static void Make(string dir){Directory.CreateDirectory(dir);int[] sizes={16,20,24,32,40,48,64,96,128,256};var blocks=new List<byte[]>();foreach(int n in sizes){using(var b=Draw(n))using(var ms=new MemoryStream()){b.Save(ms,ImageFormat.Png);byte[] png=ms.ToArray();File.WriteAllBytes(Path.Combine(dir,"logo-"+n+".png"),png);if(n==256)File.WriteAllBytes(Path.Combine(dir,"logo.png"),png);blocks.Add(png);}}using(var output=File.Create(Path.Combine(dir,"app.ico")))using(var w=new BinaryWriter(output)){w.Write((ushort)0);w.Write((ushort)1);w.Write((ushort)sizes.Length);int offset=6+16*sizes.Length;for(int i=0;i<sizes.Length;i++){w.Write((byte)(sizes[i]==256?0:sizes[i]));w.Write((byte)(sizes[i]==256?0:sizes[i]));w.Write((byte)0);w.Write((byte)0);w.Write((ushort)1);w.Write((ushort)32);w.Write(blocks[i].Length);w.Write(offset);offset+=blocks[i].Length;}foreach(var b in blocks)w.Write(b);}}

}
'@ -ReferencedAssemblies System.Drawing.dll
[YrtMusicOriginalIcon]::Make($PSScriptRoot)
