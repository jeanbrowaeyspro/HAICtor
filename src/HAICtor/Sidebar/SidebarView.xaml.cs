using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sidebar;

/// <summary>
/// Barre latérale : arbre des groupes, projets, environnements et sessions, recherche et filtres, rangement par
/// glisser-déposer dans un groupe ou entre deux éléments (les règles de dépôt sont dans <see cref="SidebarViewModel.CanDrop"/>).
/// </summary>
public partial class SidebarView : UserControl
{
    private Point? _dragStart;
    private TreeNode? _dragged;
    private TreeNode? _dropTarget;
    private bool _clearMarksOnUp;
    private readonly DragScroller _dragScroller;

    public SidebarView()
    {
        InitializeComponent();
        _dragScroller = new DragScroller(Tree);
    }

    private SidebarViewModel? ViewModel => DataContext as SidebarViewModel;

    /// <summary>Ctrl+Maj+F (Ctrl+F sans chat affiché) : curseur dans la recherche, texte déjà saisi sélectionné.</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Info-bulle d'une ligne recalculée au survol : l'heure de dernière activité d'une session vieillit.</summary>
    private void OnNodeToolTipOpening(object sender, ToolTipEventArgs e) =>
        ((sender as FrameworkElement)?.DataContext as TreeNode)?.RefreshToolTip();

    private void OnDashboardRowClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } viewModel)
            viewModel.IsDashboardSelected = true;
    }

    /// <summary>Échap efface la recherche et les filtres.</summary>
    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || ViewModel is not { } viewModel)
            return;
        viewModel.Filter.Clear();
        e.Handled = true;
    }

    /// <summary>L'élément visuel touché et ses parents, jusqu'à l'élément de l'arbre qui le contient compris.</summary>
    private static IEnumerable<DependencyObject> AncestorsUpToItem(object? source)
    {
        for (var element = source as DependencyObject; element is not null;
             element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            yield return element;
            if (element is TreeViewItem)
                yield break;
        }
    }

    /// <summary>Élément de l'arbre qui contient l'élément visuel touché, null sur la zone vide.</summary>
    private static TreeViewItem? ItemAt(object? source) => AncestorsUpToItem(source).OfType<TreeViewItem>().FirstOrDefault();

    /// <summary>Clic sur le bouton "+" d'une ligne : ni glisser ni double-clic (le bouton empêche déjà la sélection).</summary>
    private static bool IsOnRowButton(object? source) => AncestorsUpToItem(source).Any(e => e is Button);

    /// <summary>Noeud de l'arbre sous l'élément visuel touché, null sur la zone vide.</summary>
    private static TreeNode? NodeAt(object? source) => ItemAt(source)?.DataContext as TreeNode;

    /// <summary>
    /// Place du dépôt selon la hauteur de la souris sur la ligne survolée : sur un groupe, quart haut avant, quart bas
    /// après, milieu dedans ; sur un autre noeud, moitié haute avant, moitié basse après. Une place refusée revient à
    /// "dedans" (session déposée sur un projet).
    /// </summary>
    private DropPlacement PlacementAt(DragEventArgs e, TreeNode source, TreeNode? target)
    {
        if (target is null
            || ItemAt(e.OriginalSource) is not { } item
            || item.Template?.FindName("PART_Header", item) is not FrameworkElement { ActualHeight: > 0 } row)
            return DropPlacement.Inside;
        var ratio = e.GetPosition(row).Y / row.ActualHeight;
        var placement = target is GroupNode
            ? ratio < 0.25 ? DropPlacement.Before : ratio > 0.75 ? DropPlacement.After : DropPlacement.Inside
            : ratio < 0.5 ? DropPlacement.Before : DropPlacement.After;
        return ViewModel?.CanDrop(source, target, placement) == true ? placement : DropPlacement.Inside;
    }

    private void OnTreeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsOnEmptyArea(e.OriginalSource))
        {
            ClearSelection();
            return;
        }
        if (HandleMarkClick(e))
            return;
        _dragged = IsOnRowButton(e.OriginalSource) ? null : NodeAt(e.OriginalSource);
        _dragStart = _dragged is null ? null : e.GetPosition(Tree);
    }

    private void OnArchivedMouseDown(object sender, MouseButtonEventArgs e) => HandleMarkClick(e);

    /// <summary>
    /// Sélection multiple au clic : Ctrl+clic ajoute ou retire une session, Maj+clic prend les sessions affichées
    /// depuis la dernière cliquée, sans changer la session affichée (vrai : clic traité). Un clic simple vide la
    /// sélection multiple, au relâchement s'il tombe sur une de ses sessions (elle peut être glissée avec les autres).
    /// </summary>
    private bool HandleMarkClick(MouseButtonEventArgs e)
    {
        _clearMarksOnUp = false;
        if (ViewModel is not { } viewModel || IsOnRowButton(e.OriginalSource) || ItemAt(e.OriginalSource) is null)
            return false;
        var node = NodeAt(e.OriginalSource);
        var modifiers = Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift);
        if (modifiers != ModifierKeys.None && node is SessionNode session)
        {
            if (modifiers == ModifierKeys.Shift)
                viewModel.ExtendMarks(session);
            else
                viewModel.ToggleMark(session);
            e.Handled = true;
            return true;
        }
        if (node is { IsMarked: true } && viewModel.MarkedCount > 1)
            _clearMarksOnUp = true;
        else
            viewModel.ClearMarks();
        return false;
    }

    /// <summary>Relâchement d'un clic simple sur une session de la sélection multiple, sans glisser : la sélection est vidée.</summary>
    private void OnTreeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_clearMarksOnUp)
            ViewModel?.ClearMarks();
        _clearMarksOnUp = false;
    }

    /// <summary>Échap vide la sélection multiple, et sans sélection multiple, désélectionne l'élément choisi.</summary>
    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || ViewModel is not { } viewModel)
            return;
        if (viewModel.MarkedCount > 0)
            viewModel.ClearMarks();
        else
            ClearSelection();
        e.Handled = true;
    }

    /// <summary>
    /// Maj+Haut / Maj+Bas étendent la sélection multiple à la session affichée précédente ou suivante, sans changer la
    /// session affichée (avant le TreeView, qui déplacerait la sélection).
    /// </summary>
    private void OnTreePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Shift || e.Key is not (Key.Up or Key.Down) || ViewModel is not { } viewModel)
            return;
        var tree = (TreeView)sender;
        if (viewModel.ExtendMarksBy(e.Key == Key.Up ? -1 : 1, tree == ArchivedTree) is not { } reached)
            return;
        ContainerOf(tree, reached)?.BringIntoView();
        e.Handled = true;
    }

    /// <summary>Envoie un texte tapé dans l'arborescence à la session affichée ; faux s'il n'a pas pu partir.</summary>
    public Func<TextCompositionEventArgs, bool>? TypeIntoSession { get; set; }

    /// <summary>Le clavier reste sur l'arborescence après l'ouverture d'une session : la frappe va à sa saisie.</summary>
    private void OnTreeTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length > 0 && !e.Text.Any(char.IsControl) && TypeIntoSession?.Invoke(e) == true)
            e.Handled = true;
    }

    /// <summary>Ligne affichée d'un noeud, cherchée dans les branches dépliées.</summary>
    private static TreeViewItem? ContainerOf(ItemsControl parent, TreeNode node)
    {
        foreach (var item in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem container)
                continue;
            if (item == node)
                return container;
            if (container.IsExpanded && ContainerOf(container, node) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>Zone vide de l'arbre, sous ses lignes (pas sa barre de défilement).</summary>
    private static bool IsOnEmptyArea(object? source) =>
        ItemAt(source) is null && !AncestorsUpToItem(source).Any(e => e is System.Windows.Controls.Primitives.ScrollBar);

    /// <summary>Plus rien de sélectionné dans l'arbre, ni sélection multiple.</summary>
    private void ClearSelection()
    {
        if (ViewModel is not { } viewModel)
            return;
        viewModel.ClearMarks();
        viewModel.SelectedNode = null;
    }

    /// <summary>Le glisser commence quand la souris s'est assez éloignée du point de départ, bouton gauche enfoncé.</summary>
    private void OnTreeMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start || _dragged is not { } dragged)
            return;
        var offset = e.GetPosition(Tree) - start;
        if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragStart = null;
        _clearMarksOnUp = false;
        try
        {
            DragDrop.DoDragDrop(Tree, new DataObject(typeof(TreeNode), dragged), DragDropEffects.Move);
        }
        finally
        {
            _dragScroller.Stop();
        }
        SetDropTarget(null);
        _dragged = null;
    }

    private void OnTreeDragOver(object sender, DragEventArgs e)
    {
        var target = NodeAt(e.OriginalSource);
        var accepted = false;
        if (e.Data.GetData(typeof(TreeNode)) is TreeNode source)
        {
            _dragScroller.Track(e.GetPosition(Tree));
            var placement = PlacementAt(e, source, target);
            accepted = ViewModel?.CanDrop(source, target, placement) == true;
            SetDropTarget(accepted ? target : null, placement);
        }
        else
        {
            _dragScroller.Stop();
        }
        e.Effects = accepted ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnTreeDragLeave(object sender, DragEventArgs e)
    {
        _dragScroller.Stop();
        SetDropTarget(null);
    }

    private void OnTreeDrop(object sender, DragEventArgs e)
    {
        _dragScroller.Stop();
        SetDropTarget(null);
        if (e.Data.GetData(typeof(TreeNode)) is TreeNode source)
        {
            var target = NodeAt(e.OriginalSource);
            ViewModel?.Drop(source, target, PlacementAt(e, source, target));
        }
        e.Handled = true;
    }

    /// <summary>Marque le noeud survolé (cadre ou ligne d'insertion) et efface la marque du précédent.</summary>
    private void SetDropTarget(TreeNode? target, DropPlacement placement = DropPlacement.Inside)
    {
        if (_dropTarget is not null && _dropTarget != target)
            _dropTarget.DropMark = null;
        _dropTarget = target;
        if (target is not null)
            target.DropMark = placement;
    }

    /// <summary>
    /// Sélection dans l'arbre ou dans la rubrique des archivées. Quand l'un perd sa sélection parce que l'élément choisi
    /// est dans l'autre, la sélection courante est gardée.
    /// </summary>
    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is not SidebarViewModel viewModel)
            return;
        if (e.NewValue is null && viewModel.SelectedNode is { } current && !((TreeView)sender).Items.Contains(current.Root))
            return;
        viewModel.SelectedNode = e.NewValue as TreeNode;
    }

    /// <summary>
    /// Le clic droit sélectionne l'élément avant d'ouvrir son menu. Sur une session de la sélection multiple, il la
    /// garde et ouvre le menu groupé ; ailleurs, il la vide.
    /// </summary>
    private void OnItemRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ClickedNode(sender, e) is not { } node || ViewModel is not { } viewModel)
            return;
        if (node.IsMarked && viewModel.MarkedCount > 1)
            return;
        viewModel.ClearMarks();
        node.IsSelected = true;
    }

    /// <summary>Second appui d'un double-clic sur le bouton "+" d'une ligne : ignoré, pour ne lancer qu'une session.</summary>
    private void OnRowButtonMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1)
            e.Handled = true;
    }

    /// <summary>Double-clic sur un environnement ou sur un projet à un seul environnement : nouvelle session.</summary>
    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsOnRowButton(e.OriginalSource) || ClickedNode(sender, e) is { } node && ViewModel?.Open(node) == true)
            e.Handled = true;
    }

    /// <summary>
    /// Noeud de l'élément cliqué lui-même : l'événement passe aussi par les noeuds parents, qui l'ignorent (null).
    /// </summary>
    private static TreeNode? ClickedNode(object sender, MouseButtonEventArgs e)
    {
        return ItemAt(e.OriginalSource) == sender && sender is TreeViewItem { DataContext: TreeNode node } ? node : null;
    }
}
