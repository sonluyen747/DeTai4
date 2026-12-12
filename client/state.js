export function mergeVersion(current, incoming) {
  if (!current || current.id !== (incoming.id ?? incoming.orderId))
    return current;
  if (!Number.isInteger(incoming.version) || incoming.version < current.version)
    return current;
  return { ...current, ...incoming, id: current.id };
}
