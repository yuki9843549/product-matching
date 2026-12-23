using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace ProductMatcher.App;

/// <summary>値が変わったことを画面に知らせる土台。</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>ボタンを押したときの処理と、押せるかどうかの条件をまとめたもの。</summary>
public sealed class Command(Func<Task> execute, Func<bool> canExecute) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute();

    public async void Execute(object? parameter) => await execute();

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
