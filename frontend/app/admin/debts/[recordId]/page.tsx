import { AdminRoutePage } from '@/components/admin-route-page'

type DebtDetailPageProps = {
  params: Promise<{ recordId: string }>
}

export default async function DebtDetailPage({ params }: DebtDetailPageProps) {
  const { recordId } = await params
  return <AdminRoutePage section="debts" recordId={decodeURIComponent(recordId)} />
}
