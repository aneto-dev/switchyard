import Link from "next/link";

// Replaces Next.js's own page, whose inline styles the content policy blocks.
export default function NotFound() {
  return (
    <div className="space-y-3 py-16">
      <h1 className="text-2xl font-semibold tracking-tight">Page not found</h1>
      <p className="text-sm text-[var(--muted)]">It may have moved, or your demo session may have ended.</p>
      <Link href="/" className="inline-block text-sm text-[var(--accent)] underline-offset-4 hover:underline">
        Back to the shop
      </Link>
    </div>
  );
}
