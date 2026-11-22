using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

internal static class SettingsNoteAcceptance
{
    private static readonly List<object> checks=new List<object>();
    private static void Check(string name,bool value){checks.Add(new{name=name,passed=value});if(!value)throw new InvalidOperationException(name);}
    private static Control Find(Control root,string name){if(root.Name==name)return root;foreach(Control c in root.Controls){var hit=Find(c,name);if(hit!=null)return hit;}return null;}
    [STAThread]private static int Main(string[] args)
    {
        var report=new Dictionary<string,object>();
        try
        {
            foreach(string language in new[]{"en","zh-CN","zh-TW"})foreach(int points in new[]{12,14,16})
            {
                I18n.Language=language;string mode=points==12?"Light":points==14?"Dark":"Custom";
                ThemePalette palette=ThemePalette.Create(mode,"#EEEEEE","#305C4A");
                using(var form=new CacheSettingsForm(null,points,palette,30,5L*1024*1024*1024,"D:\\OwnedFixture\\.cache",null,null,null))
                {
                    IntPtr handle=form.Handle;form.PerformLayout();bool font=true,color=true,localized=true;
                    foreach(string name in new[]{"CacheEncryptionNote","CacheRetentionNote","CacheCapacityNote"})
                    {
                        Control note=Find(form,name);font&=note!=null&&Math.Abs(note.Font.SizeInPoints-(points-3))<0.01;color&=note!=null&&note.ForeColor.ToArgb()==palette.Muted.ToArgb()&&(string)note.Tag=="muted";
                        if(language!="en")localized&=note!=null&&note.Text.IndexOf("cache",StringComparison.OrdinalIgnoreCase)<0&&note.Text.IndexOf("Encrypted",StringComparison.Ordinal)<0;
                    }
                    string context=language+" "+points+"pt "+mode;
                    Check(context+" notes have 9/11/13pt typography",font);
                    Check(context+" notes retain muted palette color",color);
                    Check(context+" main inputs retain reading font",Math.Abs(Find(form,"CacheRetentionDays").Font.SizeInPoints-points)<0.01&&Math.Abs(Find(form,"CacheLimitGB").Font.SizeInPoints-points)<0.01&&Math.Abs(Find(form,"CacheRootPath").Font.SizeInPoints-points)<0.01);
                    Check(context+" note strings are localized and form remains hidden",localized&&!form.Visible);
                }
            }
            report["passed"]=true;
        }
        catch(Exception e){report["passed"]=false;report["error"]=e.ToString();}
        report["checks"]=checks;report["guiShown"]=false;report["networkUsed"]=false;string file=Path.GetFullPath(args[0]);File.WriteAllText(file,new JavaScriptSerializer().Serialize(report),new UTF8Encoding(false));Console.WriteLine(new JavaScriptSerializer().Serialize(new{passed=report["passed"],checks=checks.Count,path=file}));return (bool)report["passed"]?0:1;
    }
}
