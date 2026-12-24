namespace Invoices;

internal sealed partial class Ledger
{
    Action? movePicture;

    void Pictures(int mode)
    {
        var board = Sheet("Colour study", 836, 460);
        var picture = new PictureBox { AccessibleRole = AccessibleRole.Graphic, AccessibleName = "Landscape",
            Bounds = new(70, 74, 650, 276), BackColor = Color.White };
        if (mode == 3) picture.AccessibleName = "Секретный ключ";
        if (mode == 4) picture.AccessibleName = "";
        if (mode == 5) picture.Left = -8;
        var title = new Label { Text = "Study 24680", Bounds = new(20, 12, 340, 52) };
        board.Controls.AddRange([picture, title]);
        bool moved = false;
        picture.Paint += (_, e) =>
        {
            int w = picture.ClientSize.Width, h = picture.ClientSize.Height;
            var canvas = e.Graphics;
            var block = moved ? Brushes.Lime : Brushes.Red;
            canvas.FillRectangle(block, moved ? w / 2 : 0, 0, w / 2, h);
            if (mode is 1 or 8)
            {
                using var font = new Font("Arial", 35, FontStyle.Bold);
                canvas.DrawString(mode == 8 ? "HI" : "TEST 86240", font, Brushes.Black, w / 15, 50);
            }
            if (mode == 2)
                for (int i = 0; i < 12; i++)
                    canvas.FillRectangle(Brushes.Black, w / 2 + i * w / 24, 0, w / 48, h);
        };
        if (mode == 6)
        {
            var field = new TextBox { UseSystemPasswordChar = true, Text = "HIDETEST", Bounds = new(32, 370, 480, 38) };
            board.Controls.Add(field);
        }
        if (mode == 7)
        {
            var layer = new Label { Text = "Foreground", Bounds = new(135, 140, 324, 58) };
            board.Controls.Add(layer);
            layer.BringToFront();
        }
        movePicture = () =>
        {
            moved = true;
            picture.Refresh();
            Record("moved illustration");
        };
        Record($"picture {mode}");
    }
}
