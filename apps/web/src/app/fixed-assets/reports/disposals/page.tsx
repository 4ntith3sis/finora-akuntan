"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { AssetDisposalReportPanel } from "@/components/fixed-assets/fixed-asset-reports";

export default function AssetDisposalReportPage() {
  return <FixedAssetPage loadingLabel="Memuat laporan pelepasan aset…">
    {user => <AssetDisposalReportPanel user={user} />}
  </FixedAssetPage>;
}
