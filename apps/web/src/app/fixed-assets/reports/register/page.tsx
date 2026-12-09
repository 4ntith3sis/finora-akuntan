"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { FixedAssetRegisterReportPanel } from "@/components/fixed-assets/fixed-asset-reports";

export default function FixedAssetRegisterReportPage() {
  return <FixedAssetPage loadingLabel="Memuat laporan register aset…">
    {user => <FixedAssetRegisterReportPanel user={user} />}
  </FixedAssetPage>;
}
