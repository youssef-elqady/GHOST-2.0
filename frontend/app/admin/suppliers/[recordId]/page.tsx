import { AdminRoutePage } from '@/components/admin-route-page'

type SupplierDetailPageProps = {
  params: Promise<{ recordId: string }>
}

export default async function SupplierDetailPage({ params }: SupplierDetailPageProps) {
  const { recordId } = await params
  return <AdminRoutePage section="suppliers" recordId={recordId} />
}
