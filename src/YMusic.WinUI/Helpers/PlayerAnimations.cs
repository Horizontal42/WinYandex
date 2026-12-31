using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using UISettings = Windows.UI.ViewManagement.UISettings;

namespace YMusic.WinUI.Helpers;

internal static class PlayerAnimations
{
    private static readonly UISettings Settings = new();
    public static bool Enabled => Settings.AnimationsEnabled;

    public static void PulseLike(object sender)
    {
        if (!Enabled || sender is not Button { Content: FrameworkElement icon }) return;
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        visual.StopAnimation("Scale");
        visual.CenterPoint = new Vector3(visual.Size / 2, 0);
        var pulse = visual.Compositor.CreateVector3KeyFrameAnimation();
        pulse.InsertKeyFrame(0, Vector3.One);
        pulse.InsertKeyFrame(0.45f, new Vector3(1.2f, 1.2f, 1));
        pulse.InsertKeyFrame(1, Vector3.One);
        pulse.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Scale", pulse);
    }
}
