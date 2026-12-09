"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { AssetMovementReportPanel } from "@/components/fixed-assets/fixed-asset-reports";

export default function AssetMovementReportPage() {
  return <FixedAssetPage loadingLabel="Memuat laporan mutasi aset…">
    {user => <AssetMovementReportPanel user={user} />}
  </FixedAssetPage>;
}
