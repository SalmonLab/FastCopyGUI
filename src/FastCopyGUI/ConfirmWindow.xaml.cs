using System.Windows;
using System.Windows.Media;
using Transfer;

namespace FastCopyGUI;

public partial class ConfirmWindow : Window
{
    internal ConfirmWindow(Window owner, Settings settings, IReadOnlyList<string> sources, string? destination, bool retry)
    {
        InitializeComponent();
        Owner = owner;
        var op = settings.Operation;
        string action = PathRow.Title(op);
        string intro = retry ? "再試行　" : "";
        Heading.Text = $"{intro}{sources.Count:N0} 件を{action}しますか？";
        PathsList.ItemsSource = sources;
        Body.Text = op switch
        {
            Operation.Delete => "選んだファイルとフォルダー、その中身を完全に削除します。ごみ箱から復元できません。",
            Operation.Recycle => "対象をフォルダーの中身ごとごみ箱へ移動します。ごみ箱に入れられない場合は失敗として残します。",
            Operation.Move => "移動できた項目は元の場所からなくなります。移動できなかった項目は元の場所に残ります。",
            _ => "コピー先に同名ファイルがある場合は置き換えます。以前の内容は元に戻せません。"
        };
        if (settings.Transfers)
        {
            string policy = settings.Collision switch
            {
                Collision.Replace => "同名ファイルは上書きします。元に戻せません。",
                Collision.KeepBoth => "同名の項目は別名で残します。",
                _ => "同名ファイルはスキップします。"
            };
            Extra.Text = (op == Operation.Move ? policy + "\n" : "") + $"宛先　{destination}";
            Extra.ToolTip = destination;
        }
        else Extra.Text = retry ? "空の場合だけ整理するフォルダーの中身は削除しません。" :
            "親フォルダーとその中身を重ねて選んだ場合は、親だけを処理します。";
        Yes.Content = action + "する";
        if (op == Operation.Delete)
        {
            Understood.Visibility = Visibility.Visible;
            Yes.IsEnabled = false;
        }
        if (settings.Removes || settings.Collision == Collision.Replace)
        {
            Heading.Foreground = Yes.BorderBrush = Yes.Background = (Brush)FindResource("Red");
        }
        Loaded += (_, _) => No.Focus();
    }

    private void Proceed(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Acknowledged(object sender, RoutedEventArgs e) => Yes.IsEnabled = Understood.IsChecked == true;
}
