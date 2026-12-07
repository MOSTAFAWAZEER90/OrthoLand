using Microsoft.JSInterop;

namespace OrthoFlowAI.Web.Localization;

/// <summary>
/// The UI language of the current browser tab (Arabic or English). Pages write
/// <c>@L["English text"]</c>; in Arabic the text comes from <see cref="Arabic.Texts"/>,
/// in English the key itself is shown. The choice is kept in the browser
/// (localStorage "orthoflow-lang"); switching reloads the page so every component
/// renders in the new language and direction.
/// </summary>
public sealed class Lang
{
    public const string StorageKey = "orthoflow-lang";

    private readonly IJSRuntime _js;
    private bool _loaded;

    public Lang(IJSRuntime js) => _js = js;

    /// <summary>Arabic is the default for this product (Egyptian clinics).</summary>
    public bool IsArabic { get; private set; } = true;
    public string Code => IsArabic ? "ar" : "en";
    public string Direction => IsArabic ? "rtl" : "ltr";

    public string this[string? text] => Translate(text, IsArabic);

    /// <summary>Translated format string, e.g. L.Format("{0} patients", count).</summary>
    public string Format(string text, params object?[] args) => string.Format(this[text], args);

    /// <summary>Enum values and other codes shown to the user (e.g. "OnHold" → "On Hold" / "معلّق").</summary>
    public string Of(Enum? value) => value is null ? "" : this[Arabic.EnumText(value)];

    /// <summary>A code shown to the user that may be an enum or a string such as "InProgress" or "in_progress".</summary>
    public string Of(string? value) => string.IsNullOrWhiteSpace(value) ? "" : this[Arabic.CodeText(value)];

    /// <summary>
    /// Keys are normally English (translated via <see cref="Arabic.Texts"/>); a few pages were
    /// written in Arabic first, and those keys are translated the other way via <see cref="Arabic.English"/>.
    /// </summary>
    public static string Translate(string? text, bool arabic)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        if (arabic) return Arabic.Texts.TryGetValue(text, out var ar) ? ar : text;
        return Arabic.English.TryGetValue(text, out var en) ? en : text;
    }

    public async Task LoadAsync()
    {
        if (_loaded) return;
        try
        {
            var stored = await _js.InvokeAsync<string?>("orthoflowLang.get");
            IsArabic = stored != "en";
        }
        catch (JSException) { }
        catch (InvalidOperationException) { }
        _loaded = true;
    }

    /// <summary>Saves the other language and reloads the page.</summary>
    public async Task SwitchAsync() =>
        await _js.InvokeVoidAsync("orthoflowLang.set", IsArabic ? "en" : "ar");
}
