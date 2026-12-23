export const plural = (n, word, many = `${word}s`) => `${n.toLocaleString("en-US")} ${n === 1 ? word : many}`;

export function pickedIds(payload) {
  const ids = payload?.entityIds ?? payload?.selectedIds ?? [];
  return [...new Set(ids.map(Number).filter(id => Number.isSafeInteger(id) && id > 0))];
}

export const kinds = [
  { id: "markers", label: "Videos with my own markers" },
  { id: "groups", label: "Videos in a group with a URL" },
  { id: "eroscripts", label: "Videos with an eroscripts.com URL" },
  { id: "galleries", label: "Galleries with a URL" },
];

export const countLabel = (kind, n) => kind === "galleries" ? plural(n, "gallery", "galleries") : plural(n, "video");

export const shareQuestion = what => `Send ${what} to timestamp.trade? Everyone can see what is sent there, and it can't be taken back from here. `
  + "It includes titles, descriptions, dates, URLs, studios, performers, tags, groups with a URL, galleries, your own markers, and the files' names, sizes and fingerprints.";
