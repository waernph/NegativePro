using Avalonia.Controls;
using Avalonia.Input;

namespace NegativePro.App.Controls;

/// <summary>A small dot under a slider that resets it to its default value. Templated in MainWindow.axaml.</summary>
public class ResetDot : Button
{
    public ResetDot()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "Nollställ");
        Focusable = false;   // don't steal focus (or keyboard shortcuts) from the image
    }
}
