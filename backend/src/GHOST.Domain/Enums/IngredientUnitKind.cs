namespace GHOST.Domain.Enums;

/// <summary>
/// How an ingredient is measured (owner's ruling, 3 Dec 22:46). Every ingredient keeps its stock, its cost and its recipe
/// quantity in one base unit: grams, millilitres or pieces. A pack says how much of the base unit one carton, pack or jar
/// holds, so milk arrives by the litre carton, tea by the 250 g pack and honey by the 500 g jar without any of them being
/// counted in two different units.
/// </summary>
public enum IngredientUnitKind
{
    Weight = 1,
    Volume = 2,
    Piece = 3
}
