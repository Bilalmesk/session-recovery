#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SessionRecovery.Core;
using Windows.UI;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private static readonly string[] PaletteNames=["Default","Aurora","Daylight","Midnight","Forest","Ember","Neon","Sakura","Paper",
        "Synthwave","Voltage","Frostbite","Magma","Aqua","Solar"];
    private static readonly int[] Colours=[0,0x6c63ff,0x5c50f0,0x3c84f6,0x2dcd70,0xff7842,0xff40a0,0xd34589,0x236c76,
        0xff2daa,0x8cff3c,0x38e0ff,0xff5228,0x22e1dc,0xf05a3c];
    private bool _customPalette;
    private void ApplyPalette(DesktopPreferences? settings)
    {
        int i=settings?.Palette??0;
        bool light=i is 2 or 7 or 8 or 14;
        RequestedTheme=i==0 ? (ElementTheme)(settings?.Theme??0) : light ? ElementTheme.Light : ElementTheme.Dark;
        if(i==0 || new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            if (!_customPalette) return;
            _customPalette=false;
            foreach(var card in new[]{CaptureActions,CaptureList,RestorePanel})
            {
                card.Background=(Brush)Application.Current.Resources["StudioCard"];
                card.BorderBrush=(Brush)Application.Current.Resources["StudioStroke"];
            }
            ClearValue(BackgroundProperty);
            return;
        }
        _customPalette=true;
        int rgb=Colours[i];
        SolidColorBrush Tint(int amount)
        {
            byte Channel(int shift)=>(byte)(((light?255:14)*(100-amount)+((rgb>>shift)&255)*amount)/100);
            return new(Color.FromArgb(255,Channel(16),Channel(8),Channel(0)));
        }
        Background=Tint(6);
        foreach(var card in new[]{CaptureActions,CaptureList,RestorePanel})
        {
            card.Background=Tint(light?5:12);
            card.BorderBrush=Tint(80);
        }
    }
}
#endif
