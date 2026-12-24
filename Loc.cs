using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace UpsMode;

/// <summary>
/// Interface language. Every visible text sits in the code as a pair: Loc.T("русский", "English").
/// English is the default. The EN and RU buttons in the window switch it at once, without a restart.
/// Numbers, dates and times always follow the regional settings of Windows.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Current { get; } = new();

    public static bool En { get; private set; } = true;

    /// <summary>"ru" or "en".</summary>
    public static string Code => En ? "en" : "ru";

    /// <summary>--lang=en or --lang=ru: the language for this run only, the saved one stays.</summary>
    public static string? OneRun { get; set; }

    /// <param name="code">"ru"; anything else means English.</param>
    public static void Set(string? code)
    {
        En = code != "ru";
        Current.PropertyChanged?.Invoke(Current, new PropertyChangedEventArgs(nameof(IsEnglish)));
    }

    public static string T(string ru, string en) => En ? en : ru;

    /// <summary>The name of the program, also the name of its power plan in Windows.</summary>
    public static string AppName => T("Режим ИБП", "UPS Mode");

    /// <summary>A time of today without the date, any other day with it.</summary>
    public static string When(DateTime time) =>
        time.ToString(time.Date == DateTime.Today ? "t" : "g", CultureInfo.CurrentCulture);

    /// <summary>Texts in XAML listen to this property to change together with the language.</summary>
    public bool IsEnglish => En;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>XAML: Text="{l:T Ru='Сохранить', En='Save'}". The text changes at once when the language does.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public string Ru { get; set; } = "";
    public string En { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(Loc.IsEnglish)) { Source = Loc.Current, Mode = BindingMode.OneWay, Converter = new Pair(Ru, En) }
            .ProvideValue(serviceProvider);

    private sealed class Pair(string ru, string en) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Loc.T(ru, en);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
