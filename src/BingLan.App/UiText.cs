using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace BingLan.App;

[MarkupExtensionReturnType(typeof(string))]
public sealed class TextKeyExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => UiText.Get(key);
}

internal static class UiText
{
    // Keep Chinese embedded in the app. A missing satellite or untranslated key falls back to it.
    private static readonly ResourceManager Resources = new("BingLan.App.Resources.UserText", typeof(UiText).Assembly);

    // The rest of the interface is Chinese only. Following the system language would mix both
    // on an English Windows, so English stays opt-in until every surface is translated.
    internal static CultureInfo Culture { get; set; } = CultureInfo.GetCultureInfo("zh-CN");

    internal static string Get(string key) => Resources.GetString(key, Culture) ?? key;

    internal static string Format(string key, object value) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), value);
}
