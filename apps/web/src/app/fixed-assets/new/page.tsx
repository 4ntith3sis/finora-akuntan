"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { FixedAssetFormPanel } from "@/components/fixed-assets/fixed-asset-form";

export default function NewFixedAssetPage() {
  return <FixedAssetPage loadingLabel="Memuat form aset tetap…">
    {user => <FixedAssetFormPanel user={user} />}
  </FixedAssetPage>;
}
