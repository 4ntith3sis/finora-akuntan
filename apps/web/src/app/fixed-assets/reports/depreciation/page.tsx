"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { DepreciationReportPanel } from "@/components/fixed-assets/fixed-asset-reports";

export default function DepreciationReportPage() {
  return <FixedAssetPage loadingLabel="Memuat laporan penyusutan…">
    {user => <DepreciationReportPanel user={user} />}
  </FixedAssetPage>;
}
