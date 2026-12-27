using System.Windows.Forms;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// What picture each window of ours with a place in the taskbar has (W55-S3-AC1), read from the windows themselves on the thread that
/// draws them. Windows Forms gives a window a picture of its own unless it is told, whatever the program carries.
/// </summary>
internal static class TaskbarPictures
{
    /// <summary>True when a window drawn by this thread has a place in the taskbar, and every one that has shows Toesig's picture.</summary>
    public static bool AreToesigs(InterfaceThread ui) => ui.Run(() =>
    {
        Form[] shown = [.. Application.OpenForms.Cast<Form>().Where(form => !form.InvokeRequired && form.Visible && form.ShowInTaskbar)];
        return shown.Length > 0 && shown.All(form => ReferenceEquals(form.Icon, ToesigIcon.Shared));
    });
}
