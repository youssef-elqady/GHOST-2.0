namespace GHOST.Domain.Enums;

/// <summary>
/// Whether a drink's recipe deducts stock on a real sale (owner, 6 Dec 2026): a recipe loads as a Draft, deducts
/// nothing, and only an Approved recipe - weighed and tasted in the venue - draws from the materials. None means the
/// product has no recipe lines at all.
/// </summary>
public enum RecipeStatus
{
    None = 0,
    Draft = 1,
    Approved = 2
}
