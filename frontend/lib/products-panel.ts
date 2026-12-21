import type { Recipe } from './api-v2.ts'

/**
 * The recipe panel on the products page (components/admin-products.tsx:57 and :132, suppression 6 of 7, 21 Dec 2026).
 *
 * The panel shows a recipe only for the product it was fetched for. While another product's recipe is on its way, and for
 * anything that is not a drink, it says it is still loading instead of showing the previous drink's ingredients and cost.
 */
export function recipeForSelection(
  recipe: { id: string; data: Recipe } | null,
  selectedId: string | null,
): Recipe | null {
  if (!recipe || !selectedId || recipe.id !== selectedId) return null
  return recipe.data
}

/**
 * The add-product form's category (components/admin-products.tsx:96, suppression 7 of 7, 21 Dec 2026). The list comes from
 * the server's own catalogue, so a category the form holds that the server does not have is replaced by the first real one.
 * An empty list adopts nothing: the form keeps what it has and the built-in list is offered instead.
 */
export function categoryToAdopt(chosen: string, options: string[]): string | null {
  if (options.length === 0) return null
  return options.includes(chosen) ? null : options[0]
}
