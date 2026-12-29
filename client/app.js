(() => {
  const cfg = window.APP_CONFIG || {};
  const API_URL = (cfg.ORDER_API_URL || "http://localhost:5001").replace(/\/$/, "");
  const NOTIFY_URL = (cfg.NOTIFICATION_SERVICE_URL || "http://localhost:5002").replace(/\/$/, "");

  const state = {
    orders: [],
    statusFilter: "",
    search: "",
    activeOrderId: null,
    notifications: [],
    connection: null
  };

  const els = {
    apiBadge: document.getElementById("api-badge"),
    signalrBadge: document.getElementById("signalr-badge"),
    btnRefresh: document.getElementById("btn-refresh"),
    kpiTotal: document.getElementById("kpi-total"),
    kpiPending: document.getElementById("kpi-pending"),
    kpiProcessing: document.getElementById("kpi-processing"),
    kpiCompleted: document.getElementById("kpi-completed"),
    kpiFailed: document.getElementById("kpi-failed"),
    kpiRevenue: document.getElementById("kpi-revenue"),
    form: document.getElementById("create-order-form"),
    customerName: document.getElementById("customer-name"),
    customerEmail: document.getElementById("customer-email"),
    orderNote: document.getElementById("order-note"),
    itemsContainer: document.getElementById("items-container"),
    btnAddItem: document.getElementById("btn-add-item"),
    btnPresetOk: document.getElementById("btn-preset-ok"),
    btnPresetFail: document.getElementById("btn-preset-fail"),
    totalPreview: document.getElementById("order-total-preview"),
    formError: document.getElementById("form-error"),
    btnSubmit: document.getElementById("btn-submit-order"),
    searchInput: document.getElementById("search-input"),
    filterPills: document.querySelectorAll(".filter-pills .pill"),
    ordersTbody: document.getElementById("orders-tbody"),
    ordersCountLabel: document.getElementById("orders-count-label"),
    feed: document.getElementById("notification-feed"),
    btnClearFeed: document.getElementById("btn-clear-feed"),
    modal: document.getElementById("detail-modal"),
    modalTitle: document.getElementById("modal-title"),
    modalSubtitle: document.getElementById("modal-subtitle"),
    modalBody: document.getElementById("modal-body"),
    btnCloseModal: document.getElementById("btn-close-modal"),
    toastContainer: document.getElementById("toast-container")
  };

  function formatVnd(amount) {
    return new Intl.NumberFormat("vi-VN").format(Number(amount || 0)) + " ₫";
  }

  function formatTime(iso) {
    if (!iso) return "—";
    const d = new Date(iso);
    return d.toLocaleString("vi-VN", {
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
      day: "2-digit",
      month: "2-digit"
    });
  }

  function escapeHtml(str) {
    return String(str ?? "")
      .replaceAll("&", "&amp;")
      .replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;")
      .replaceAll('"', "&quot;")
      .replaceAll("'", "&#39;");
  }

  function setBadge(el, type, text) {
    el.className = `conn-badge badge-${type}`;
    el.innerHTML = `<span class="dot"></span><span>${escapeHtml(text)}</span>`;
  }

  function statusBadgeHtml(status) {
    return `<span class="status-badge status-${escapeHtml(status)}">${escapeHtml(status)}</span>`;
  }

  function showToast(title, message, status = "Processing") {
    const toast = document.createElement("div");
    toast.className = `toast toast-${status}`;
    toast.innerHTML = `<strong>${escapeHtml(title)}</strong><div>${escapeHtml(message)}</div>`;
    els.toastContainer.appendChild(toast);
    setTimeout(() => toast.remove(), 5000);
  }

  // Dynamic items builder
  function addItemRow(data = { productName: "", quantity: 1, unitPrice: 150000 }) {
    const row = document.createElement("div");
    row.className = "item-row";
    row.innerHTML = `
      <input type="text" class="item-name" placeholder="Tên sản phẩm" required value="${escapeHtml(data.productName)}" />
      <input type="number" class="item-qty" min="1" step="1" placeholder="SL" required value="${escapeHtml(data.quantity)}" />
      <input type="number" class="item-price" min="0" step="1000" placeholder="Đơn giá" required value="${escapeHtml(data.unitPrice)}" />
      <button type="button" class="btn btn-ghost btn-xs btn-remove-item" title="Xoá dòng">✕</button>
    `;

    row.querySelector(".btn-remove-item").addEventListener("click", () => {
      if (els.itemsContainer.children.length > 1) {
        row.remove();
        updateTotalPreview();
      }
    });
    row.querySelectorAll("input").forEach((inp) => inp.addEventListener("input", updateTotalPreview));
    els.itemsContainer.appendChild(row);
    updateTotalPreview();
  }

  function setItems(list) {
    els.itemsContainer.innerHTML = "";
    list.forEach((item) => addItemRow(item));
  }

  function getFormItems() {
    return Array.from(els.itemsContainer.querySelectorAll(".item-row")).map((row) => ({
      productName: row.querySelector(".item-name").value.trim(),
      quantity: Number(row.querySelector(".item-qty").value),
      unitPrice: Number(row.querySelector(".item-price").value)
    }));
  }

  function updateTotalPreview() {
    const total = getFormItems().reduce((sum, i) => sum + (i.quantity || 0) * (i.unitPrice || 0), 0);
    els.totalPreview.textContent = formatVnd(total);
  }

  function applyPresetSuccess() {
    els.customerName.value = "Trần Minh Khoa";
    els.customerEmail.value = "khoa.tran@example.com";
    els.orderNote.value = "Giao giờ hành chính";
    setItems([
      { productName: "Bàn phím cơ Keychron K2", quantity: 1, unitPrice: 1850000 },
      { productName: "Chuột không dây Logitech MX", quantity: 2, unitPrice: 1200000 }
    ]);
  }

  function applyPresetFail() {
    els.customerName.value = "Lê Thu Hà";
    els.customerEmail.value = "ha.le@example.com";
    els.orderNote.value = "Test đơn hàng lỗi tồn kho";
    setItems([
      { productName: "Laptop Gaming OUT_OF_STOCK", quantity: 1, unitPrice: 25000000 }
    ]);
  }

  // API calls
  async function checkApiHealth() {
    try {
      const res = await fetch(`${API_URL}/health`);
      if (res.ok) {
        setBadge(els.apiBadge, "ok", "API: Sẵn sàng");
      } else {
        setBadge(els.apiBadge, "warn", `API: Lỗi (${res.status})`);
      }
    } catch {
      setBadge(els.apiBadge, "err", "API: Mất kết nối");
    }
  }

  async function fetchStats() {
    try {
      const res = await fetch(`${API_URL}/orders/stats`);
      if (!res.ok) return;
      const stats = await res.json();
      els.kpiTotal.textContent = stats.totalOrders;
      els.kpiPending.textContent = stats.pendingCount;
      els.kpiProcessing.textContent = stats.processingCount;
      els.kpiCompleted.textContent = stats.completedCount;
      els.kpiFailed.textContent = stats.failedCount;
      els.kpiRevenue.textContent = formatVnd(stats.totalCompletedRevenue);
    } catch {
      // handled by health badge
    }
  }

  async function fetchOrders(highlightOrderId = null) {
    try {
      const params = new URLSearchParams({ page: "1", pageSize: "50" });
      if (state.statusFilter) params.set("status", state.statusFilter);
      if (state.search.trim()) params.set("search", state.search.trim());

      const res = await fetch(`${API_URL}/orders?${params.toString()}`);
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const data = await res.json();
      state.orders = data.items || [];
      els.ordersCountLabel.textContent = `${data.totalCount ?? state.orders.length} đơn`;
      renderOrders(highlightOrderId);
    } catch (err) {
      console.error("Failed to fetch orders:", err);
      els.ordersTbody.innerHTML = `<tr><td colspan="6" class="empty-cell">Không thể tải danh sách đơn hàng từ ${escapeHtml(API_URL)}.</td></tr>`;
    }
  }

  function renderOrders(highlightOrderId = null) {
    if (state.orders.length === 0) {
      els.ordersTbody.innerHTML = `<tr><td colspan="6" class="empty-cell">Chưa có đơn hàng phù hợp.</td></tr>`;
      return;
    }

    els.ordersTbody.innerHTML = state.orders.map((o) => `
      <tr data-id="${escapeHtml(o.id)}" class="${o.id === highlightOrderId ? "row-flash" : ""}">
        <td><span class="order-code">${escapeHtml(o.orderNumber)}</span></td>
        <td>
          <div><strong>${escapeHtml(o.customerName)}</strong></div>
          <div class="muted small">${escapeHtml(o.customerEmail || "—")}</div>
        </td>
        <td>${o.totalQuantity}</td>
        <td><strong>${formatVnd(o.totalAmount)}</strong></td>
        <td>${statusBadgeHtml(o.status)}</td>
        <td class="muted small">${formatTime(o.createdAtUtc)}</td>
      </tr>
    `).join("");

    els.ordersTbody.querySelectorAll("tr[data-id]").forEach((tr) => {
      tr.addEventListener("click", () => openOrderDetail(tr.dataset.id));
    });
  }

  async function openOrderDetail(orderId) {
    if (state.activeOrderId && state.connection?.state === signalR.HubConnectionState.Connected) {
      state.connection.invoke("LeaveOrderGroup", state.activeOrderId).catch(() => {});
    }

    state.activeOrderId = orderId;
    if (state.connection?.state === signalR.HubConnectionState.Connected) {
      state.connection.invoke("JoinOrderGroup", orderId).catch(() => {});
    }

    els.modal.classList.remove("hidden");
    els.modalTitle.textContent = "Đang tải chi tiết...";
    els.modalSubtitle.textContent = orderId;
    els.modalBody.innerHTML = `<p class="muted">Đang tải dữ liệu đơn hàng...</p>`;

    await refreshOrderDetail(orderId);
  }

  async function refreshOrderDetail(orderId) {
    try {
      const res = await fetch(`${API_URL}/orders/${orderId}`);
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const o = await res.json();
      els.modalTitle.textContent = `Đơn hàng ${o.orderNumber}`;
      els.modalSubtitle.innerHTML = `${statusBadgeHtml(o.status)} · ID: <code>${escapeHtml(o.id)}</code>`;

      const itemsRows = (o.items || []).map((i) => `
        <tr>
          <td>${escapeHtml(i.productName)}</td>
          <td>${i.quantity}</td>
          <td>${formatVnd(i.unitPrice)}</td>
          <td><strong>${formatVnd(i.lineTotal)}</strong></td>
        </tr>
      `).join("");

      const timelineItems = (o.statusHistories || []).map((h) => `
        <li class="tl-${escapeHtml(h.toStatus)}">
          <div>
            ${h.fromStatus ? `${statusBadgeHtml(h.fromStatus)} → ` : ""}${statusBadgeHtml(h.toStatus)}
            <span class="muted small"> · ${escapeHtml(h.changedBy)} · ${formatTime(h.changedAtUtc)}</span>
          </div>
          <div class="small">${escapeHtml(h.note)}</div>
        </li>
      `).join("");

      els.modalBody.innerHTML = `
        <div class="detail-grid">
          <div><span>Khách hàng</span><strong>${escapeHtml(o.customerName)}</strong></div>
          <div><span>Email</span><strong>${escapeHtml(o.customerEmail || "—")}</strong></div>
          <div><span>Tổng tiền</span><strong>${formatVnd(o.totalAmount)}</strong></div>
          <div><span>Thời điểm tạo</span><strong>${formatTime(o.createdAtUtc)}</strong></div>
          ${o.note ? `<div style="grid-column: 1/-1"><span>Ghi chú</span><strong>${escapeHtml(o.note)}</strong></div>` : ""}
          ${o.failureReason ? `<div style="grid-column: 1/-1"><span style="color:#dc2626">Lý do thất bại</span><strong style="color:#991b1b">${escapeHtml(o.failureReason)}</strong></div>` : ""}
        </div>

        <div>
          <h4 style="margin:0 0 8px">Sản phẩm (${(o.items || []).length})</h4>
          <table class="orders-table">
            <thead>
              <tr><th>Tên sản phẩm</th><th>SL</th><th>Đơn giá</th><th>Thành tiền</th></tr>
            </thead>
            <tbody>${itemsRows}</tbody>
          </table>
        </div>

        <div>
          <h4 style="margin:0 0 10px">Lịch sử chuyển trạng thái</h4>
          <ul class="timeline">${timelineItems}</ul>
        </div>
      `;
    } catch (err) {
      els.modalBody.innerHTML = `<div class="alert alert-error">Không thể tải chi tiết đơn hàng: ${escapeHtml(err.message)}</div>`;
    }
  }

  function closeModal() {
    if (state.activeOrderId && state.connection?.state === signalR.HubConnectionState.Connected) {
      state.connection.invoke("LeaveOrderGroup", state.activeOrderId).catch(() => {});
    }
    state.activeOrderId = null;
    els.modal.classList.add("hidden");
  }

  // Notifications feed
  function addNotification(evt, prepend = true) {
    if (prepend) {
      state.notifications.unshift(evt);
    } else {
      state.notifications.push(evt);
    }
    if (state.notifications.length > 50) state.notifications.length = 50;
    renderNotifications();
  }

  function renderNotifications() {
    if (state.notifications.length === 0) {
      els.feed.innerHTML = `<li class="feed-empty">Đang chờ sự kiện thay đổi trạng thái đơn hàng...</li>`;
      return;
    }
    els.feed.innerHTML = state.notifications.map((n) => `
      <li class="feed-item">
        <div class="feed-left">
          <span class="order-code">${escapeHtml(n.orderNumber)}</span>
          ${n.previousStatus ? `${statusBadgeHtml(n.previousStatus)} → ` : ""}${statusBadgeHtml(n.newStatus)}
          <span>${escapeHtml(n.message)}</span>
        </div>
        <span class="muted small">${formatTime(n.changedAtUtc)}</span>
      </li>
    `).join("");
  }

  async function fetchRecentNotifications() {
    try {
      const res = await fetch(`${NOTIFY_URL}/notifications/recent`);
      if (!res.ok) return;
      const recent = await res.json();
      state.notifications = Array.isArray(recent) ? recent : [];
      renderNotifications();
    } catch {
      // ignore if service still starting
    }
  }

  // Submit order
  async function handleSubmitOrder(e) {
    e.preventDefault();
    els.formError.classList.add("hidden");
    els.btnSubmit.disabled = true;
    els.btnSubmit.textContent = "Đang gửi...";

    try {
      const payload = {
        customerName: els.customerName.value.trim(),
        customerEmail: els.customerEmail.value.trim() || null,
        note: els.orderNote.value.trim() || null,
        items: getFormItems()
      };

      const res = await fetch(`${API_URL}/orders`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(payload)
      });

      if (!res.ok) {
        const errBody = await res.json().catch(() => null);
        const messages = errBody?.errors?.order?.join(" ") || errBody?.title || `Lỗi HTTP ${res.status}`;
        throw new Error(messages);
      }

      const created = await res.json();
      showToast(`Đã tạo ${created.orderNumber}`, "Đơn hàng đã được lưu & đẩy vào RabbitMQ.", "Pending");
      await Promise.all([fetchOrders(created.id), fetchStats()]);
    } catch (err) {
      els.formError.textContent = err.message;
      els.formError.classList.remove("hidden");
    } finally {
      els.btnSubmit.disabled = false;
      els.btnSubmit.textContent = "Gửi đơn hàng vào hệ thống";
    }
  }

  // SignalR setup
  async function startSignalR() {
    if (typeof signalR === "undefined") {
      setBadge(els.signalrBadge, "err", "SignalR: Không tải được SDK");
      return;
    }

    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`${NOTIFY_URL}/hubs/orders`)
      .withAutomaticReconnect([0, 2000, 5000, 10000])
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    connection.on("OrderStatusChanged", async (evt) => {
      addNotification(evt, true);
      showToast(
        `${evt.orderNumber}: ${evt.newStatus}`,
        evt.message || "Trạng thái đơn hàng đã được cập nhật.",
        evt.newStatus
      );
      await Promise.all([fetchOrders(evt.orderId), fetchStats()]);
      if (state.activeOrderId === evt.orderId) {
        await refreshOrderDetail(evt.orderId);
      }
    });

    connection.onreconnecting(() => {
      setBadge(els.signalrBadge, "warn", "SignalR: Đang kết nối lại...");
    });

    connection.onreconnected(() => {
      setBadge(els.signalrBadge, "ok", "SignalR: Đã kết nối");
      if (state.activeOrderId) {
        connection.invoke("JoinOrderGroup", state.activeOrderId).catch(() => {});
      }
      fetchOrders();
      fetchStats();
    });

    connection.onclose(() => {
      setBadge(els.signalrBadge, "err", "SignalR: Mất kết nối");
    });

    state.connection = connection;

    try {
      await connection.start();
      setBadge(els.signalrBadge, "ok", "SignalR: Đã kết nối");
    } catch {
      setBadge(els.signalrBadge, "err", "SignalR: Chưa kết nối");
      setTimeout(() => {
        if (connection.state === signalR.HubConnectionState.Disconnected) {
          startSignalR();
        }
      }, 5000);
    }
  }

  // Event bindings
  els.btnAddItem.addEventListener("click", () => addItemRow());
  els.btnPresetOk.addEventListener("click", applyPresetSuccess);
  els.btnPresetFail.addEventListener("click", applyPresetFail);
  els.form.addEventListener("submit", handleSubmitOrder);
  els.btnRefresh.addEventListener("click", () => {
    checkApiHealth();
    fetchStats();
    fetchOrders();
    fetchRecentNotifications();
  });
  els.btnClearFeed.addEventListener("click", () => {
    state.notifications = [];
    renderNotifications();
  });
  els.btnCloseModal.addEventListener("click", closeModal);
  els.modal.addEventListener("click", (e) => {
    if (e.target === els.modal) closeModal();
  });
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && !els.modal.classList.contains("hidden")) closeModal();
  });

  let searchTimer;
  els.searchInput.addEventListener("input", () => {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(() => {
      state.search = els.searchInput.value;
      fetchOrders();
    }, 250);
  });

  els.filterPills.forEach((pill) => {
    pill.addEventListener("click", () => {
      els.filterPills.forEach((p) => p.classList.remove("active"));
      pill.classList.add("active");
      state.statusFilter = pill.dataset.status;
      fetchOrders();
    });
  });

  // Boot
  applyPresetSuccess();
  checkApiHealth();
  fetchStats();
  fetchOrders();
  fetchRecentNotifications();
  startSignalR();
})();
