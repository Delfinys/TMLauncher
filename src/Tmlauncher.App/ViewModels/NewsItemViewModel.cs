namespace Tmlauncher.App.ViewModels;

/// <summary>Одна новость на главной (пока из launcher.json, позже — из API сайта).</summary>
public sealed class NewsItemViewModel
{
    public string Title { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Date { get; init; } = "";
    public string Tag { get; init; } = "";
    public string Url { get; init; } = "";

    /// <summary>Подпись кнопки «Читать» (из ui.texts, подставляется при загрузке).</summary>
    public string ReadMoreText { get; init; } = "";

    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);
    public bool HasDate => !string.IsNullOrWhiteSpace(Date);
    public bool HasTag => !string.IsNullOrWhiteSpace(Tag);
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
}
