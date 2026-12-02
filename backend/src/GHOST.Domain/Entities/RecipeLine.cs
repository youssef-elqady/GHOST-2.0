using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>One component of a drink: this much of an ingredient (in the ingredient's own unit) goes into one serving.</summary>
public sealed class RecipeLine : BaseEntity
{
    public Guid ProductId { get; private set; }
    public Guid IngredientId { get; private set; }
    public decimal Quantity { get; private set; }

    private RecipeLine()
    {
    }

    public static RecipeLine Create(Guid productId, Guid ingredientId, decimal quantity)
    {
        if (productId == Guid.Empty || ingredientId == Guid.Empty)
            throw new BusinessRuleValidationException("The drink and the ingredient are required.");
        if (productId == ingredientId)
            throw new BusinessRuleValidationException("A drink cannot be its own ingredient.");
        var line = new RecipeLine { ProductId = productId, IngredientId = ingredientId };
        line.SetQuantity(quantity);
        return line;
    }

    public void SetQuantity(decimal quantity)
    {
        if (quantity <= 0 || quantity > 100000 || decimal.Round(quantity, 3) != quantity)
            throw new BusinessRuleValidationException("The recipe quantity must be greater than zero with at most three decimal places.");
        Quantity = quantity;
        MarkAsUpdated();
    }
}
