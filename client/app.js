import { mergeVersion } from "./state.js";
const $ = (s) => document.querySelector(s);
const money = (n) =>
  new Intl.NumberFormat("vi-VN", { style: "currency", currency: "VND" }).format(
    n,
  );
const time = (t) => new Date(t).toLocaleString("vi-VN");
const names = {
  Pending: "Đang chờ",
  Preparing: "Đang chế biến",
  Ready: "Sẵn sàng",
  Cancelled: "Đã hủy",
};
const escape = (s) =>
  String(s).replace(
    /[&<>"']/g,
    (c) =>
      ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[
        c
      ],
  );
let menu = [],
  cart = new Map(),
  category = "Tất cả",
  current = null,
  stream = null,
  watchToken = 0,
  submitting = false;
function errorAt(selector, message = "") {
  const el = $(selector);
  el.textContent = message;
  el.hidden = !message;
}
async function api(path, options = {}) {
  const res = await fetch("/api" + path, {
    ...options,
    headers: { "Content-Type": "application/json", ...options.headers },
  });
  const data = await res.json();
  if (!res.ok)
    throw new Error(data.error?.message ?? "Không thể kết nối dịch vụ");
  return data;
}
function renderMenu() {
  $("#menu-count").textContent = `${menu.length} món ngon`;
  $("#filters").innerHTML = ["Tất cả", ...new Set(menu.map((m) => m.category))]
    .map(
      (c) =>
        `<button class="filter ${category === c ? "active" : ""}" data-category="${escape(c)}" aria-pressed="${category === c}">${escape(c)}</button>`,
    )
    .join("");
  $("#menu-grid").innerHTML = menu
    .filter((m) => category === "Tất cả" || m.category === category)
    .map(
      (m) =>
        `<article class="menu-card"><div class="food-art food-${m.id}"><span aria-hidden="true">${escape(m.icon)}</span><small>${escape(m.category)}</small></div><div class="food-info"><h3>${escape(m.name)}</h3><p>${escape(m.description)}</p><div class="price-row"><strong>${money(m.price)}</strong><button class="add" data-add="${m.id}" aria-label="Thêm ${escape(m.name)}">+</button></div></div></article>`,
    )
    .join("");
}
function renderCart() {
  let total = 0,
    count = 0;
  $("#cart-items").innerHTML =
    [...cart]
      .map(([id, quantity]) => {
        const m = menu.find((m) => m.id === id);
        total += m.price * quantity;
        count += quantity;
        return `<div class="cart-line"><div class="mini-food" aria-hidden="true">${m.icon}</div><div class="cart-line-body"><strong>${escape(m.name)}</strong><small>${money(m.price)}</small><div class="quantity"><button type="button" data-adjust="${id}" data-delta="-1" aria-label="Giảm ${escape(m.name)}">−</button><span>${quantity}</span><button type="button" data-adjust="${id}" data-delta="1" aria-label="Tăng ${escape(m.name)}" ${quantity >= 99 ? "disabled" : ""}>+</button></div></div><strong>${money(m.price * quantity)}</strong></div>`;
      })
      .join("") ||
    '<div class="empty"><span>♧</span><strong>Chưa có món nào</strong><p>Thêm một chút ngon lành<br>từ thực đơn bên cạnh nhé.</p></div>';
  $("#cart-count").textContent = count;
  $("#cart-total").textContent = money(total);
  $("#submit").disabled = !count || submitting;
}
$("#filters").addEventListener("click", (e) => {
  const b = e.target.closest("[data-category]");
  if (b) {
    category = b.dataset.category;
    renderMenu();
  }
});
$("#menu-grid").addEventListener("click", (e) => {
  const b = e.target.closest("[data-add]");
  if (b) {
    const id = Number(b.dataset.add);
    cart.set(id, Math.min(99, (cart.get(id) || 0) + 1));
    renderCart();
  }
});
$("#cart-items").addEventListener("click", (e) => {
  const b = e.target.closest("[data-adjust]");
  if (b) {
    const id = Number(b.dataset.adjust),
      qty = (cart.get(id) || 0) + Number(b.dataset.delta);
    if (qty <= 0) cart.delete(id);
    else cart.set(id, Math.min(99, qty));
    renderCart();
  }
});
function renderOrder() {
  if (!current) return;
  const o = current,
    step = ["Pending", "Preparing", "Ready"].indexOf(o.status);
  $("#tracking").hidden = false;
  $("#order-detail").innerHTML =
    `<div class="order-top"><div><strong>${escape(o.customerName)}</strong><p class="muted">${time(o.createdAt)} · Phiên bản ${o.version}</p><code>${o.id}</code></div><span class="badge ${o.status}">${names[o.status]}</span></div>${o.status === "Cancelled" ? '<div class="cancelled-note">Đơn hàng đã được hủy.</div>' : `<ol class="steps">${["Pending", "Preparing", "Ready"].map((s, i) => `<li class="${i <= step ? "done" : ""}"><span>${i < step ? "✓" : i + 1}</span><strong>${names[s]}</strong></li>`).join("")}</ol>`}<div class="order-items">${o.items.map((i) => `<div><span>${i.quantity} × ${escape(i.name)}</span><strong>${money(i.quantity * i.unitPrice)}</strong></div>`).join("")}<div class="total"><span>Tổng thanh toán</span><strong>${money(o.total)}</strong></div></div>${o.status === "Pending" ? '<button id="cancel-order" class="danger">Hủy đơn đang chờ</button>' : ""}`;
}
async function refreshCurrent(token = watchToken) {
  if (!current) return;
  const id = current.id;
  try {
    const snapshot = await api("/orders/" + id);
    if (token !== watchToken || current?.id !== id) return;
    current = mergeVersion(current, snapshot);
    renderOrder();
    errorAt("#tracking-error");
  } catch (e) {
    if (token === watchToken) errorAt("#tracking-error", e.message);
  }
}
async function watchOrder(order, scroll = true) {
  watchToken++;
  const token = watchToken;
  stream?.close();
  current = order;
  renderOrder();
  $("#order-id").value = order.id;
  $("#connection").textContent = "Đang kết nối cập nhật…";
  $("#connection").classList.remove("live");
  stream = new EventSource("/events/orders/" + order.id);
  stream.onopen = () => {
    if (token !== watchToken) return;
    $("#connection").textContent = "● Cập nhật trực tiếp";
    $("#connection").classList.add("live");
    void refreshCurrent(token);
  };
  stream.onerror = () => {
    if (token !== watchToken) return;
    $("#connection").textContent = "Mất kết nối trực tiếp · Đang thử lại";
    $("#connection").classList.remove("live");
    // HTTP 503 can close EventSource permanently. Retry only for this order.
    if (stream.readyState === EventSource.CLOSED) {
      setTimeout(() => {
        if (token === watchToken && navigator.onLine) void watchOrder(current, false);
      }, 2500);
    }
  };
  stream.addEventListener("order-status", (e) => {
    if (token !== watchToken) return;
    try {
      const event = JSON.parse(e.data);
      if (
        event.orderId !== current.id ||
        !names[event.status] ||
        event.version <= current.version
      )
        return;
      current = mergeVersion(current, event);
      renderOrder();
      void loadOrders();
    } catch {
      void refreshCurrent(token);
    }
  });
  if (scroll)
    $("#tracking").scrollIntoView({ behavior: "smooth", block: "start" });
}
$("#checkout").addEventListener("submit", async (e) => {
  e.preventDefault();
  if (submitting || !cart.size) return;
  submitting = true;
  renderCart();
  errorAt("#checkout-error");
  $("#submit").textContent = "Đang gửi đơn…";
  try {
    const order = await api("/orders", {
      method: "POST",
      body: JSON.stringify({
        customerName: $("#customer").value,
        items: [...cart].map(([menuItemId, quantity]) => ({
          menuItemId,
          quantity,
        })),
      }),
    });
    cart.clear();
    await watchOrder(order);
    await loadOrders();
  } catch (e) {
    errorAt("#checkout-error", e.message);
  } finally {
    submitting = false;
    $("#submit").textContent = "Đặt món ngay →";
    renderCart();
  }
});
$("#order-detail").addEventListener("click", async (e) => {
  if (e.target.id !== "cancel-order") return;
  const id = current.id,
    token = watchToken;
  e.target.disabled = true;
  try {
    const next = await api("/orders/" + id + "/cancel", { method: "POST" });
    if (token === watchToken) {
      current = mergeVersion(current, next);
      renderOrder();
      errorAt("#tracking-error");
    }
    await loadOrders();
  } catch (e) {
    await refreshCurrent(token);
    if (token === watchToken) errorAt("#tracking-error", e.message);
  }
});
async function loadOrders() {
  try {
    const orders = await api("/orders");
    $("#order-list").innerHTML =
      orders
        .map(
          (o) =>
            `<button class="order-row" data-order="${o.id}"><span><strong>${escape(o.customerName)}</strong><small>${o.id.slice(0, 8)}… · ${time(o.createdAt)}</small></span><span class="badge ${o.status}">${names[o.status]}</span><span aria-hidden="true">↗</span></button>`,
        )
        .join("") ||
      '<p class="muted">Chưa có đơn hàng. Hãy đặt món đầu tiên!</p>';
    errorAt("#lookup-error");
  } catch (e) {
    errorAt("#lookup-error", e.message);
  }
}
async function lookup(id) {
  try {
    const o = await api("/orders/" + encodeURIComponent(id.trim()));
    errorAt("#lookup-error");
    await watchOrder(o);
  } catch (e) {
    errorAt("#lookup-error", e.message);
  }
}
$("#lookup").addEventListener("submit", (e) => {
  e.preventDefault();
  void lookup($("#order-id").value);
});
$("#order-list").addEventListener("click", (e) => {
  const b = e.target.closest("[data-order]");
  if (b) void lookup(b.dataset.order);
});
$("#refresh-orders").addEventListener("click", loadOrders);
// Snapshot polling also repairs gaps while the notification broker reconnects.
setInterval(() => {
  if (current) void refreshCurrent();
}, 5000);
window.addEventListener("beforeunload", () => stream?.close());
window.addEventListener("offline", () => {
  stream?.close();
  watchToken++;
  if (current) {
    $("#connection").textContent = "Mất kết nối trực tiếp · Đang thử lại";
    $("#connection").classList.remove("live");
  }
});
window.addEventListener("online", () => {
  if (current) void watchOrder(current, false);
});
renderCart();
try {
  menu = await api("/menu");
  renderMenu();
} catch (e) {
  $("#menu-grid").textContent =
    "Không tải được thực đơn. Vui lòng tải lại trang.";
  errorAt("#global-error", e.message);
}
await loadOrders();
