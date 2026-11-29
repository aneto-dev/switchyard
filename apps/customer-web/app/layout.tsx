import type { Metadata } from "next";
import Link from "next/link";
import { readBasket } from "@/lib/basket";
import "./globals.css";

export const metadata: Metadata = {
  title: {
    default: "Switchyard Cycles",
    template: "%s | Switchyard Cycles",
  },
  description: "Bikes and kit from the Switchyard demo shop.",
};

export default async function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>) {
  const basket = await readBasket();
  const itemCount = basket.lines.reduce((sum, line) => sum + line.quantity, 0);

  return (
    <html lang="en">
      <body>
        <header className="border-b border-[var(--border)] bg-[color:var(--surface)]/80">
          <div className="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-3 px-4 py-4 md:px-6">
            <Link href="/" className="text-sm font-semibold tracking-wide no-underline">
              Switchyard <span className="text-[var(--accent)]">Cycles</span>
            </Link>
            <div className="flex items-center gap-4">
              <p className="hidden text-xs text-[var(--muted)] sm:block">Demo shop. Products and prices are synthetic.</p>
              <Link href="/orders" className="text-sm underline-offset-4 hover:underline">
                My orders
              </Link>
              <Link href="/basket" className="text-sm underline-offset-4 hover:underline">
                Basket{itemCount > 0 ? ` (${itemCount})` : ""}
              </Link>
            </div>
          </div>
        </header>
        <main className="mx-auto max-w-6xl px-4 py-8 md:px-6">{children}</main>
      </body>
    </html>
  );
}
