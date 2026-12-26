using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Rasmo.Explorer;

static class Appearance
{
    const string Settings=@"HKEY_CURRENT_USER\Software\RasmoExplorer";
    const string Personalize=@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public static string Mode {get;private set;}="System";
    public static bool Light {get;private set;}
    public static event Action Changed;

    public static void Start(Application app) {
        Mode=Registry.GetValue(Settings,"Theme",null) as string ?? "System";
        Apply();
        void Preference(object sender,UserPreferenceChangedEventArgs args) {
            if(!app.Dispatcher.HasShutdownStarted) app.Dispatcher.BeginInvoke(new Action(()=>Apply()));
        }
        SystemEvents.UserPreferenceChanged+=Preference;
        app.Exit+=(_,_)=>SystemEvents.UserPreferenceChanged-=Preference;
    }
    public static void Select(string mode) {
        Mode=mode;
        Apply();
        try {Registry.SetValue(Settings,"Theme",mode);}
        catch(Exception ex) {MessageBox.Show(ex.Message,"Save theme");}
    }
    internal static void Apply(bool? preview=null) {
        bool light=preview ?? (Mode=="Light" || Mode=="System" && Registry.GetValue(Personalize,"AppsUseLightTheme",1) is not 0);
        if(light==Light) return;
        Light=light;
        Ui.RefreshColors();
        var resources=Application.Current.Resources;
        foreach(var key in resources.Keys.OfType<string>().Where(k=>k.StartsWith("Tone")).ToArray())
            resources[key]=new SolidColorBrush(Resolve(key.Substring(4)));
        Changed?.Invoke();
    }
    internal static Color Resolve(string hex) {
        int separator=hex.IndexOf('|');
        if(separator>=0)
            return (Color)ColorConverter.ConvertFromString("#"+(Light?hex.Substring(separator+1):hex.Substring(0,separator)));
        var c=(Color)ColorConverter.ConvertFromString("#"+hex);
        if(!Light) return c;
        if(c.R==c.G && c.G==c.B) {
            byte shade=(byte)(c.R<32?255:Math.Max(25,285-c.R));
            return Color.FromArgb(c.A,shade,shade,shade);
        }
        string tone=hex switch {
            "171719"=>"F5F6F8",
            "315D83" or "264D70" or "224F76" or "304F63" or "244963"=>"BCDFFF",
            "244F4F"=>"CDEDEB", "345238" or "286747"=>"CBECD4", "655121"=>"FCEBB7",
            "6B3C29"=>"FFD8C6", "693441"=>"FFD5DE", "53396B"=>"E9D4FF",
            "29455B" or "365D76" or "17577E" or "304D66"=>"CDE8FF",
            "B0B9C1" or "AAB5C0" or "AABBD4" or "AABBCD" or "CBD8E5" or "C2FFDB"=>"40566B",
            "A4DEFE" or "C7E9FF" or "7ACFFF" or "8ACFFF" or "77CFFF" or "60CDFF" or "69DAFF"=>"0069A3",
            "FF9898" or "FF9999"=>"AF2525",
            "101820"=>"F8FAFC",
            _=>null
        };
        return tone==null?c:(Color)ColorConverter.ConvertFromString("#"+tone);
    }
}
