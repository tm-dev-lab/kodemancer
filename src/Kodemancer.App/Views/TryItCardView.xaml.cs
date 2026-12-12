using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Finish;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22i: the report's "Try it" card. The planner's sentences that mix words and code (why there is nothing to run, where the
/// part is) are drawn as inline runs from Presentation's parts; Copied, or why not, is said once (polite). No rule lives here.
/// </summary>
public sealed partial class TryItCardView : UserControl
{
    private readonly LiveAnnouncer _live = new();
    private TryItCard? _card;

    internal TryItCardView(FinishViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        Show(ViewModel.TryIt);
    }

    public FinishViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FinishViewModel.TryIt))
            Show(ViewModel.TryIt);
    }

    private void Show(TryItCard? card)
    {
        if (_card is not null)
            _card.PropertyChanged -= OnCardChanged;
        _card = card;
        if (card is not null)
            card.PropertyChanged += OnCardChanged;
        Inlines.Fill(NothingBody, card?.Section.NothingBody ?? []);
        Inlines.Fill(WhereText, card?.Section.Where ?? []);
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TryItCard.Outcome) && _card is { } card)
            _live.Announce(OutcomeText, card.Outcome);
    }
}
