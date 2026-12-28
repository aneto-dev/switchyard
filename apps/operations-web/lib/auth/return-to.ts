// Only ever send an operator back to an orders page on this site, whatever the query string says.
export function safeReturnTo(value: string | null | undefined): string {
  const here = "http://operations.invalid";

  if (!value || !URL.canParse(value, here)) {
    return "/orders";
  }

  const url = new URL(value, here);

  return url.origin === here && /^\/orders(\/|$)/.test(url.pathname) ? url.pathname + url.search : "/orders";
}
