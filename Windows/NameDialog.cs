using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class NameDialog : Form
{
    readonly TextBox input = new();

    public string Value
    {
        get => input.Text.Trim();
        set => input.Text = value;
    }

    public NameDialog(string current)
    {
        Text = "自定义猫名";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(320, 118);
        var label = new Label { Text = "给它起个名字（留空则使用默认称呼）", Location = new Point(12, 12), Width = 296 };
        input.Location = new Point(12, 38);
        input.Width = 296;
        input.Text = current;
        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Location = new Point(140, 74), Width = 78 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(228, 74), Width = 78 };
        Controls.Add(label);
        Controls.Add(input);
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
