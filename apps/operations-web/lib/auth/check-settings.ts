import { authConfig } from "@/lib/auth/config";

// Loaded once when the server starts. Next.js would log an error thrown here and carry on, so wrong
// sign-in settings end the process instead of failing every request.
try {
  authConfig();
} catch (error) {
  console.error(error instanceof Error ? error.message : error);
  process.exit(1);
}
