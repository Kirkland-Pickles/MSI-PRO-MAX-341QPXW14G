using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MonitorControl;

public partial class MainWindow
{
    private static readonly string[] PositionDigits = ["Thousand", "Hundred", "Tens", "Ones"];

    private Point? ReadPosition(string feature)
    {
        int? ReadAxis(char axis)
        {
            int value = 0;
            foreach (var place in PositionDigits)
            {
                if (PresentValue($"{feature}CusPos{axis}{place}") is not int digit || digit is < 0 or > 9)
                    return null;
                value = value * 10 + digit;
            }
            return value;
        }
        return ReadAxis('X') is int x && ReadAxis('Y') is int y ? new Point(x, y) : null;
    }

    private void AddCustomPosition(Panel card, string feature, string title, int maximumX, int maximumY)
    {
        if (!IsOnline || PresentValue(feature + "ShowOn") != 4 || ReadPosition(feature) is not { } current)
            return;

        var row = Row(card, title, subtitle: "Enter a horizontal (X) and vertical (Y) position on the monitor’s scale.");
        var inputs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var horizontal = Coordinate("Horizontal position", current.X, maximumX);
        var vertical = Coordinate("Vertical position", current.Y, maximumY);
        inputs.Children.Add(horizontal);
        inputs.Children.Add(vertical);
        var apply = ActionButton("Apply", () =>
        {
            if (firmwareBusy || PictureModePending)
                return;
            if (!int.TryParse(horizontal.Text, out var x) || x < 0 || x > maximumX ||
                !int.TryParse(vertical.Text, out var y) || y < 0 || y > maximumY)
            {
                Report($"Enter X from 0 to {maximumX} and Y from 0 to {maximumY}.", true);
                return;
            }
            var changes = new Dictionary<string, int> { [feature + "ShowOn"] = 4 };
            AddAxis('X', x);
            AddAxis('Y', y);
            Flush();
            Enqueue(new(changes));

            void AddAxis(char axis, int value)
            {
                for (int index = PositionDigits.Length - 1; index >= 0; index--)
                {
                    changes[$"{feature}CusPos{axis}{PositionDigits[index]}"] = value % 10;
                    value /= 10;
                }
            }
        });
        inputs.Children.Add(apply);
        Put(row, inputs, 1);

        TextBox Coordinate(string label, double value, int maximum)
        {
            var input = new TextBox { Text = $"{value:0}", Width = 48, MaxLength = 3, Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(7, 4, 7, 4), ToolTip = $"{label} · 0–{maximum}" };
            AutomationProperties.SetName(input, $"{title}, {label}");
            return input;
        }
    }
}
