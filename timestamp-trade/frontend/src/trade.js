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

export const shareParts = [
  { option: "shareDetails", label: "Descriptions" },
  { option: "sharePerformers", label: "Performers" },
  { option: "shareTags", label: "Tags" },
  { option: "shareGroups", label: "Groups with a URL", always: "groups" },
  { option: "shareGalleries", label: "Galleries" },
  { option: "shareFiles", label: "File names, sizes and fingerprints", always: "galleries" },
];

export function shareQuestion(what, options, kind) {
  const parts = shareParts.filter(part => options[part.option] || part.always === kind)
    // Galleries are sent with their videos, but without their groups or other galleries.
    .filter(part => kind !== "galleries" || !["shareGroups", "shareGalleries"].includes(part.option));
  const sent = ["titles", "dates", "URLs", "studios", "metadata server IDs", ...(kind === "galleries" ? [] : ["your own markers"]), ...parts.map(part => part.label.toLowerCase().replace("url", "URL"))];
  return `Send ${what} to timestamp.trade? Everyone can see what is sent there, and it can't be taken back from here. `
    + `It includes ${sent.slice(0, -1).join(", ")} and ${sent.at(-1)}.`;
}
