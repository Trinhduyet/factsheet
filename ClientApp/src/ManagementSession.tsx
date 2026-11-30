import { Sparkles } from "lucide-react";
import { useEffect, useState, type FormEvent, type ReactNode } from "react";
import { Button } from "./components/ui/button";
import { Input } from "./components/ui/input";

export type SignedInUser = { userName: string; isAdmin: boolean };

function landingPage(): string {
  const returnUrl = new URLSearchParams(window.location.search).get("returnUrl");
  if (returnUrl?.startsWith("/") && !returnUrl.startsWith("//") && !returnUrl.includes("\\")) {
    const target = new URL(returnUrl, window.location.origin);
    if (target.origin === window.location.origin && /^\/(?:$|companies\/?$|(?:designer|data|settings|site-widget)\/[^/]+\/?$)/.test(target.pathname)) {
      return `${target.pathname}${target.search}${target.hash}`;
    }
  }
  return "/companies";
}

export function ManagementSession({ children }: { children: (user: SignedInUser, signOut: () => Promise<void>) => ReactNode }) {
  const [user, setUser] = useState<SignedInUser | null>(null);
  const [checking, setChecking] = useState(true);
  const [error, setError] = useState("");
  const [pending, setPending] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    const load = async () => {
      try {
        const response = await fetch("/api/auth/session", { signal: controller.signal });
        if (response.status !== 401) {
          const account = await sessionResponse(response);
          if (window.location.pathname === "/login") window.location.replace(landingPage());
          else setUser(account);
        }
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to check the management session.");
      } finally {
        if (!controller.signal.aborted) setChecking(false);
      }
    };
    void load();
    return () => controller.abort();
  }, []);

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setError("");
    setPending(true);
    const fields = new FormData(event.currentTarget);

    try {
      const response = await fetch("/api/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ userName: fields.get("username"), password: fields.get("password") }),
      });
      const account = await sessionResponse(response);
      if (window.location.pathname === "/login") window.location.replace(landingPage());
      else setUser(account);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to sign in.");
    } finally {
      setPending(false);
    }
  }

  async function signOut() {
    const response = await fetch("/api/auth/logout", { method: "POST" });
    if (!response.ok && response.status !== 401) throw new Error("Unable to sign out. Try again.");
    window.location.replace("/login");
  }

  if (user) return children(user, signOut);

  return <main className="grid min-h-screen place-items-center bg-slate-100 px-5 text-slate-900">
    <section className="w-full max-w-sm rounded-xl border border-slate-200 bg-white p-7 shadow-sm" aria-labelledby="management-sign-in">
      <span className="mb-4 grid size-10 place-items-center rounded-lg bg-emerald-100 text-emerald-800"><Sparkles size={21} /></span>
      <h1 id="management-sign-in" className="text-xl font-semibold">Sign in to Factsheet</h1>
      {error && <p role="alert" className="mt-4 rounded-md bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {checking ? <p role="status" className="mt-4 text-sm text-slate-600">Checking your session…</p> :
        <form className="mt-5 space-y-4" onSubmit={event => void signIn(event)}>
          <label className="block text-sm font-medium">Username<Input className="mt-1.5" name="username" autoComplete="username" maxLength={80} required /></label>
          <label className="block text-sm font-medium">Password<Input className="mt-1.5" name="password" type="password" autoComplete="current-password" maxLength={256} required /></label>
          <Button type="submit" className="w-full" disabled={pending}>{pending ? "Signing in…" : "Sign in"}</Button>
        </form>}
    </section>
  </main>;
}

async function sessionResponse(response: Response): Promise<SignedInUser> {
  if (response.ok) return response.json() as Promise<SignedInUser>;
  if (response.status === 429) throw new Error("Too many sign-in attempts. Try again in one minute.");
  const details = await response.json().catch(() => null) as { message?: string } | null;
  throw new Error(details?.message || `Management sign-in failed (${response.status}).`);
}
