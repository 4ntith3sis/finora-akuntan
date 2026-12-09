"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { DepreciationPanel } from "@/components/fixed-assets/depreciation-panel";

export default function DepreciationPage() {
  return <FixedAssetPage loadingLabel="Memuat penyusutan aset…">
    {user => <DepreciationPanel user={user} />}
  </FixedAssetPage>;
}
