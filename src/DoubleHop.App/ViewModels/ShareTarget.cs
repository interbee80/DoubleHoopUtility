namespace DoubleHop.App.ViewModels;

/// <summary>
/// Элемент списка в окне «Ссылки и QR»: протокол или туннель A ↔ B.
/// <see cref="Model"/> — соответствующий ServiceViewModel или TunnelViewModel.
/// </summary>
public sealed record ShareTarget(string Title, string Subtitle, object Model);
