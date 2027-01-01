import { useEffect, useState } from "react";
import { api } from "./api";

let cached: string | null = null;
let pending: Promise<string> | null = null;
const listeners = new Set<(platform: string) => void>();

export function getHostPlatform(): Promise<string> {
  if (cached !== null) return Promise.resolve(cached);
  if (!pending) {
    pending = api
      .toolStatuses()
      .then((res) => {
        cached = res?.platform ?? "";
        listeners.forEach((listener) => listener(cached!));
        return cached;
      })
      .catch(() => "");
  }
  return pending;
}

function detectNavigatorPlatform(): string | null {
  if (typeof navigator === "undefined") return null;
  const fingerprint = `${navigator.platform ?? ""} ${navigator.userAgent ?? ""}`;
  if (/Mac/i.test(fingerprint)) return "macos";
  if (/Win/i.test(fingerprint)) return "windows";
  if (/Linux/i.test(fingerprint)) return "linux";
  return null;
}

export function useHostPlatform(): string | null {
  const [platform, setPlatform] = useState<string | null>(() => cached ?? detectNavigatorPlatform());
  useEffect(() => {
    let alive = true;
    const update = (next: string) => {
      if (alive) setPlatform(next);
    };
    listeners.add(update);
    void getHostPlatform().then(update);
    return () => {
      alive = false;
      listeners.delete(update);
    };
  }, []);
  return platform;
}
