// Server-side client for the Switchyard catalogue API. Only server components import this,
// so the API base URL never reaches the browser.

export type CatalogueVariant = {
  variantId: string;
  skuCode: string;
  name: string;
  unitPriceAmount: number;
  currency: string;
};

export type CatalogueProduct = {
  productId: string;
  slug: string;
  name: string;
  description: string;
  variants: CatalogueVariant[];
};

export class CatalogueApiError extends Error {}

const apiBaseUrl = process.env.SWITCHYARD_API_URL ?? "http://localhost:5000";

export async function listProducts(): Promise<CatalogueProduct[]> {
  let response: Response;

  try {
    response = await fetch(new URL("/api/catalogue/products", apiBaseUrl), { cache: "no-store" });
  } catch {
    throw new CatalogueApiError("The shop is unavailable right now. Please try again shortly.");
  }

  if (!response.ok) {
    throw new CatalogueApiError("The shop is unavailable right now. Please try again shortly.");
  }

  return (await response.json()) as CatalogueProduct[];
}
