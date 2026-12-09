"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { FixedAssetRegisterPanel } from "@/components/fixed-assets/fixed-asset-register";

export default function FixedAssetsPage() {
  return <FixedAssetPage loadingLabel="Memuat aset tetap…">
    {user => <FixedAssetRegisterPanel user={user} />}
  </FixedAssetPage>;
}
