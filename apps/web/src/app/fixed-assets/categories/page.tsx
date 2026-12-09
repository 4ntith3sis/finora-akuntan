"use client";

import { FixedAssetPage } from "@/components/fixed-assets/fixed-asset-ui";
import { FixedAssetCategoriesPanel } from "@/components/fixed-assets/fixed-asset-categories";

export default function FixedAssetCategoriesPage() {
  return <FixedAssetPage loadingLabel="Memuat kategori aset tetap…">
    {user => <FixedAssetCategoriesPanel user={user} />}
  </FixedAssetPage>;
}
