import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { safeReturnTo } from "@/lib/auth/return-to";
import { currentOperator, signInRequired } from "@/lib/auth/session";

export const metadata: Metadata = { title: "Sign in" };

type SearchParams = Promise<Record<string, string | string[] | undefined>>;

export default async function SignInPage({ searchParams }: { searchParams: SearchParams }) {
  const params = await searchParams;
  const returnTo = safeReturnTo(typeof params.returnTo === "string" ? params.returnTo : null);

  if ((await currentOperator()) || !signInRequired()) {
    redirect(returnTo);
  }

  return (
    <div className="mx-auto max-w-sm space-y-6 py-16">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">Sign in</h1>
        <p className="mt-1 text-sm text-[var(--muted)]">Use your operator account to view and fulfil orders.</p>
      </div>
      {params.error ? (
        <p role="alert" className="rounded-md border border-rose-400/40 bg-rose-400/10 px-4 py-3 text-sm text-rose-100">
          Sign-in didn&apos;t complete. Please try again.
        </p>
      ) : null}
      {/* A link, not a form: form-action would also apply to every redirect inside the identity provider. */}
      <a
        href={`/auth/sign-in?${new URLSearchParams({ returnTo })}`}
        className="block w-full rounded-md bg-sky-400/90 px-4 py-2 text-center text-sm font-medium text-slate-950 no-underline hover:bg-sky-300"
      >
        Sign in
      </a>
    </div>
  );
}
