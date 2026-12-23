using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace ProductMatcher.App;

public partial class MainWindow : Window, IDialogs
{
    private const string CsvFilter = "CSVファイル (*.csv)|*.csv|すべてのファイル (*.*)|*.*";
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel(this);
        DataContext = _viewModel;
        Loaded += async (_, _) =>
            await _viewModel.LoadAsync(Path.Combine(AppContext.BaseDirectory, "assets"));
        Closed += (_, _) => _viewModel.Dispose();
    }

    public string? AskOpenPath()
    {
        var dialog = new OpenFileDialog { Title = "注文のCSVを開く", Filter = CsvFilter };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public string? AskSavePath()
    {
        var dialog = new SaveFileDialog
        {
            Title = "照合結果を保存",
            Filter = CsvFilter,
            FileName = $"照合結果_{DateTime.Now:yyyyMMdd_HHmm}.csv",
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public string GetClipboardText() => Clipboard.ContainsText() ? Clipboard.GetText() : "";

    public bool Confirm(string message) => MessageBox.Show(
        this, message, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    public void ShowError(string message) => MessageBox.Show(
        this, message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
}
