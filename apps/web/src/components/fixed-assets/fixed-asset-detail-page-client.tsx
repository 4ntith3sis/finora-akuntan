"use client";

import { FixedAssetPage } from "./fixed-asset-ui";
import { FixedAssetDetailPanel } from "./fixed-asset-detail";

export function FixedAssetDetailPageClient() {
  return <FixedAssetPage loadingLabel="Memuat detail aset tetap…">
    {user => <FixedAssetDetailPanel user={user} />}
  </FixedAssetPage>;
}
