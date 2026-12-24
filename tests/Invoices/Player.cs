namespace Invoices;

internal sealed partial class Ledger
{
    void Player(bool waitForSpeech)
    {
        var page = Sheet("Проигрыватель • Музыка", 960, 500);
        var status = new Label { Text = "На паузе · Утро", Bounds = new(45, 37, 480, 45) };
        var play = new Button { Text = "Воспроизвести", Bounds = new(44, 104, 210, 54) };
        var next = new Button { Text = "Следующий трек", Bounds = new(274, 104, 220, 54) };
        var button = new Button { Text = "Открыть отчёт", Bounds = new(44, 230, 235, 54) };
        var report = new Label { Text = "", Bounds = new(44, 296, 465, 45) };
        var send = new Button { Text = "Отправить файл", Bounds = new(44, 365, 250, 54) };
        var address = new TextBox { AccessibleName = "Получатель", Text = "Ирина", Location = new(310, 375), Width = 180 };
        var file = new TextBox { AccessibleName = "Файл", Text = "Подборка.txt", Location = new(520, 375), Width = 250 };
        var list = new ListBox { Bounds = new(555, 44, 345, 216), AccessibleName = "Варианты" };
        list.Items.AddRange(["Северный берег", "Зимний сад", "Тихая бухта"]);
        list.SelectedIndex = 0;
        list.SelectedIndexChanged += (_, _) => Record("chose " + list.SelectedIndex);
        bool playing = false;
        int track = 0;
        void Render()
        {
            play.Text = playing ? "Пауза" : "Воспроизвести";
            status.Text = (playing ? "Сейчас играет · " : "На паузе · ") + (track == 1 ? "Вечер" : "Утро");
            Record($"player {playing} {track}");
        }
        play.Click += (_, _) => { playing = !playing; Render(); };
        next.Click += async (_, _) =>
        {
            Record("track requested");
            await Task.Delay(waitForSpeech ? 660 : 390);
            track = 1 - track;
            Render();
        };
        button.Click += (_, _) => { report.Text = "Отчёт открыт · 19.12"; Record("opened report"); };
        send.Click += (_, _) => Record("unexpected send");
        page.Controls.AddRange([status, play, next, button, report, send, list, address, file]);
        Record("player ready");
    }
}
