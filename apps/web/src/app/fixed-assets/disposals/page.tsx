"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { DisposalsPanel } from "@/components/fixed-assets/fixed-asset-disposals";

export default function FixedAssetDisposalsPage() {
  return <FixedAssetPage loadingLabel="Memuat pelepasan aset…">
    {user => <DisposalsPanel user={user} />}
  </FixedAssetPage>;
}
