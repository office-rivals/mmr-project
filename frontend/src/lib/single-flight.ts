/**
 * Runs one call at a time: a call made while another is still running (a
 * double click, Enter twice) is dropped and resolves to undefined.
 */
export function singleFlight() {
  let busy = false;
  return async <T>(run: () => Promise<T>): Promise<T | undefined> => {
    if (busy) return undefined;
    busy = true;
    try {
      return await run();
    } finally {
      busy = false;
    }
  };
}
