import type { Metadata } from "next";
import Link from "next/link";
import "./globals.css";

export const metadata: Metadata = {
  title: {
    default: "Switchyard Cycles",
    template: "%s | Switchyard Cycles",
  },
  description: "Bikes and kit from the Switchyard demo shop.",
};

export default function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    <html lang="en">
      <body>
        <header className="border-b border-[var(--border)] bg-[color:var(--surface)]/80">
          <div className="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-3 px-4 py-4 md:px-6">
            <Link href="/" className="text-sm font-semibold tracking-wide no-underline">
              Switchyard <span className="text-[var(--accent)]">Cycles</span>
            </Link>
            <p className="text-xs text-[var(--muted)]">Demo shop. Products and prices are synthetic.</p>
          </div>
        </header>
        <main className="mx-auto max-w-6xl px-4 py-8 md:px-6">{children}</main>
      </body>
    </html>
  );
}
