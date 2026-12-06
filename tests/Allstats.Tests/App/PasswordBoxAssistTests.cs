using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Windows.Data;
using Allstats.App.Controls;

namespace Allstats.Tests.App;

public class PasswordBoxAssistTests
{
    private sealed class Source : INotifyPropertyChanged
    {
        private string _value = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Value
        {
            get => _value;
            set
            {
                _value = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        }
    }

    // WPF controls need a single-threaded apartment.
    private static void OnSta(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static (PasswordBox Box, Source Source) Bound()
    {
        var source = new Source();
        var box = new PasswordBox();
        BindingOperations.SetBinding(box, PasswordBoxAssist.BoundPasswordProperty,
            new Binding(nameof(Source.Value)) { Source = source, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        return (box, source);
    }

    [Fact]
    public void Typing_reaches_a_view_model_that_starts_empty() => OnSta(() =>
    {
        (PasswordBox box, Source source) = Bound();

        box.Password = "valor-de-teste";

        Assert.Equal("valor-de-teste", source.Value);
    });

    [Fact]
    public void Clearing_the_view_model_clears_the_box_and_typing_still_works() => OnSta(() =>
    {
        (PasswordBox box, Source source) = Bound();
        box.Password = "primeiro";

        source.Value = string.Empty;
        Assert.Equal(string.Empty, box.Password);

        box.Password = "segundo";
        Assert.Equal("segundo", source.Value);
    });
}
