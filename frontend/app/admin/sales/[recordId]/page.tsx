import { AdminRoutePage } from '@/components/admin-route-page'

type SaleDetailPageProps = {
  params: Promise<{ recordId: string }>
}

export default async function SaleDetailPage({ params }: SaleDetailPageProps) {
  const { recordId } = await params
  return <AdminRoutePage section="sales" recordId={recordId} />
}
