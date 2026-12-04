import { AdminRoutePage } from '@/components/admin-route-page'

type IngredientLedgerPageProps = {
  params: Promise<{ recordId: string }>
}

export default async function IngredientLedgerPage({ params }: IngredientLedgerPageProps) {
  const { recordId } = await params
  return <AdminRoutePage section="ingredients" recordId={decodeURIComponent(recordId)} />
}
