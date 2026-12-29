"use client";

import { useRouter } from "next/navigation";
import { useEffect } from "react";

const intervalMs = 3000;
const maxRefreshes = 40;

// Reloads the order while a service is working on it. Gives up after two minutes without a change,
// so a forgotten tab does not keep calling the API.
export function RefreshWhileWorking() {
  const router = useRouter();

  useEffect(() => {
    let refreshes = 0;
    const timer = setInterval(() => {
      refreshes += 1;
      router.refresh();

      if (refreshes >= maxRefreshes) {
        clearInterval(timer);
      }
    }, intervalMs);

    return () => clearInterval(timer);
  }, [router]);

  return null;
}
