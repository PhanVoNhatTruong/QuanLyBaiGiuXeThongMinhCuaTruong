const $ = id => document.getElementById(id);
let me, chosenImage, page, users = [], lots = [], slots = [], types = [], rates = [], tickets = [], timer, serial = 0;
let lanes = [];

const admin = () => me?.role === "QUAN_TRI_VIEN";
const esc = x => String(x ?? "").replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;").replaceAll('"', "&quot;");
const money = n => Number(n).toLocaleString("vi-VN") + " ₫";
const date = x => new Date(x).toLocaleString("vi-VN");
const role = x => x === "QUAN_TRI_VIEN" ? "Quản trị viên" : "Nhân viên";
const unitName = (u, step = 1) => { const c = (u || "GIO").toUpperCase(); if (c === "MOC_0H") return "ngày (qua 00:00)"; const b = ({ GIO: "giờ", PHUT: "phút", GIAY: "giây", NGAY: "ngày" })[c] || "giờ"; return Number(step) > 1 ? (Number(step) + " " + b) : b; };
const opt = (id, label) => '<option value="' + esc(id) + '">' + esc(label) + '</option>';
const badge = (ok, on = "Hoạt động", off = "Tạm khóa") => '<span class="badge ' + (ok ? '' : 'maint') + '">' + (ok ? on : off) + '</span>';
const table = (heads, rows) =>
  '<div class="scroll"><table><thead><tr>' + heads.map(x => '<th>' + x + '</th>').join('') + '</tr></thead><tbody>' +
  (rows.length
    ? rows.map(r => '<tr>' + r.map(c => '<td>' + c + '</td>').join('') + '</tr>').join('')
    : '<tr><td colspan="' + heads.length + '">Không có dữ liệu phù hợp.</td></tr>') +
  '</tbody></table></div>';

const PAGE_META = {
  dashboard: { title: "Tổng quan bãi giữ xe", crumb: "Tổng quan", sub: "Theo dõi nhanh sức chứa bãi xe, lượt gửi và trạng thái vận hành trong ngày tại Đại học Nha Trang." },
  lots: { title: "Sơ đồ & Quản lý bãi xe", crumb: "Sơ đồ bãi", sub: "Xem trực quan từng vị trí trống, đang có xe hoặc đang bảo trì theo bãi và loại phương tiện." },
  history: { title: "Lịch sử lượt vào / ra", crumb: "Lịch sử", sub: "Tra cứu toàn bộ lượt xe vào, ra và các trường hợp hiệu chỉnh đóng vé do quên quẹt hoặc bỏ xe." },
  intake: { title: "Tiếp nhận phương tiện vào bãi", crumb: "Tiếp nhận xe", sub: "Tải ảnh biển số để hệ thống tự động phát hiện, chuẩn hóa biển số VN và tạo phiếu QR." },
  tickets: { title: "Danh sách xe đang gửi", crumb: "Xe đang gửi", sub: "Tìm nhanh phương tiện theo mã vé hoặc biển số để chuyển thẳng sang bước thanh toán trả xe." },
  checkout: { title: "Trả xe & Thanh toán", crumb: "Trả xe", sub: "Tra cứu bằng mã vé, biển số hoặc quét ảnh biển số ra để tính phí tự động và in biên lai." },
  rates: { title: "Bảng giá gửi xe theo giờ", crumb: "Bảng giá", sub: "Quản lý đơn giá theo từng loại phương tiện. Giá mới chỉ áp dụng cho các vé tạo sau khi cập nhật." },
  reports: { title: "Báo cáo doanh thu trong ngày", crumb: "Báo cáo", sub: "Tổng hợp số vé đã thanh toán, doanh thu và lượt phương tiện vào bãi hôm nay." },
  users: { title: "Quản lý tài khoản hệ thống", crumb: "Tài khoản", sub: "Cấp tài khoản nhân viên, phân quyền quản trị và quản lý trạng thái hoạt động." }
};

function toast(msg) {
  clearTimeout(timer);
  $("toast").textContent = msg;
  $("toast").hidden = false;
  timer = setTimeout(() => $("toast").hidden = true, 4000);
}

function printCard(html) {
  $("printSheet").innerHTML = html;
  window.print();
}

async function api(url, opts = {}) {
  const r = await fetch(url, opts), d = await r.json().catch(() => ({}));
  if (r.status === 401) {
    showLogin();
    throw Error(d.message || (url === "/api/auth/me" ? "" : "Vui lòng đăng nhập lại."));
  }
  if (!r.ok) throw Error(d.message || d.detail || "Yêu cầu thất bại (" + r.status + ").");
  return d;
}

let lastLocalMutationAt = 0;
let realtimeSource = null;
let realtimeTimer = null;

function disconnectRealtime() {
  if (realtimeSource) {
    realtimeSource.close();
    realtimeSource = null;
  }
}

function connectRealtime() {
  disconnectRealtime();
  if (typeof EventSource === "undefined") return;
  const es = new EventSource("/api/events/stream");
  realtimeSource = es;
  es.onmessage = ev => {
    let info = null;
    try { info = JSON.parse(ev.data); } catch {}
    clearTimeout(realtimeTimer);
    realtimeTimer = setTimeout(async () => {
      if (!me) return;
      const modalOpen = $("modal")?.open || $("pwdModal")?.open;
      const livePages = ["dashboard", "lots", "tickets", "history", "rates", "reports", "users"];
      if (!modalOpen && livePages.includes(page)) {
        await openPage(page);
      }
      if (info?.message && Date.now() - lastLocalMutationAt > 1200) {
        toast("Cập nhật trực tiếp: " + info.message);
      }
    }, 150);
  };
}

const post = (url, data) => {
  lastLocalMutationAt = Date.now();
  return api(url, {
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify(data)
});
};

function showLogin() {
  disconnectRealtime();
  me = null;
  serial++;
  $("modal").close();
  $("app").classList.add("hidden");
  $("login").classList.remove("hidden");
  $("password").value = "";
}

async function checkAlprHealth() {
  const pill = $("alprStatus");
  if (!pill) return;
  try {
    const h = await api("/api/ocr/health");
    pill.classList.toggle("online", !!h.ready);
    pill.classList.toggle("offline", !h.ready);
    pill.querySelector(".alpr-label").textContent = h.ready ? "Quét sẵn sàng" : "Chưa bật quét";
  } catch {
    pill.classList.remove("online");
    pill.classList.add("offline");
    pill.querySelector(".alpr-label").textContent = "Chưa bật quét";
  }
}

async function boot() {
  try {
    me = await api("/api/auth/me");
    $("login").classList.add("hidden");
    $("app").classList.remove("hidden");
    $("userName").textContent = me.fullName;
    $("userRole").textContent = role(me.role);
    $("userAvatar").textContent = (me.fullName || me.username || "N").trim().charAt(0).toUpperCase();
    document.querySelectorAll(".admin-only").forEach(x => x.classList.toggle("hidden", !admin()));
    checkAlprHealth();
    connectRealtime();
    await openPage("dashboard");
  } catch (e) {
    showLogin();
    $("loginError").textContent = e.message;
  }
}

$("loginForm").onsubmit = async e => {
  e.preventDefault();
  try {
    await post("/api/auth/login", {
      username: $("username").value,
      password: $("password").value,
      remember: $("remember").checked
    });
    location.reload();
  } catch (x) {
    $("loginError").textContent = x.message;
  }
};

$("logout").onclick = async () => {
  try { await api("/api/auth/logout", { method: "POST" }); location.reload(); }
  catch (e) { toast(e.message); }
};

$("changePwdBtn").onclick = () => {
  $("userDropdown")?.classList.add("hidden");
  if (!me) return;
  $("heading").textContent = "Đổi mật khẩu";
  $("fields").innerHTML =
    '<label>Mật khẩu hiện tại<input name="currentPassword" type="password" autocomplete="current-password" required></label>' +
    '<label>Mật khẩu mới (tối thiểu 10 ký tự)<input name="newPassword" type="password" autocomplete="new-password" minlength="10" maxlength="128" required></label>' +
    '<label>Nhập lại mật khẩu mới<input name="confirmPassword" type="password" autocomplete="new-password" minlength="10" maxlength="128" required></label>';
  $("formError").textContent = "";
  const f = $("editor");
  $("modal").showModal();
  f.onsubmit = async e => {
    e.preventDefault();
    const data = Object.fromEntries(new FormData(f));
    if (data.newPassword !== data.confirmPassword) {
      $("formError").textContent = "Mật khẩu nhập lại không khớp.";
      return;
    }
    $("save").disabled = true;
    try {
      const res = await post("/api/auth/change-password", {
        currentPassword: data.currentPassword,
        newPassword: data.newPassword
      });
      $("modal").close();
      toast(res.message || "Đổi mật khẩu thành công.");
    } catch (err) {
      $("formError").textContent = err.message;
    } finally {
      $("save").disabled = false;
    }
  };
};

const paths = [
  "M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z",
  "M4 3h16v18H4z M10 17V7h3a3 3 0 0 1 0 6h-3",
  "M12 8v4l3 2 M3 12a9 9 0 1 0 3-6.7L3 8 M3 3v5h5",
  "M3 6h18v13H3zM3 10h18M7 15h4",
  "M4 3v17h17M9 16V9M14 16V4M19 16v-5",
  "M8 8a4 4 0 1 0 8 0 4 4 0 1 0-8 0M4 21a8 7 0 0 1 16 0"
];

document.querySelectorAll(".topnav button").forEach((b, i) => {
  b.insertAdjacentHTML("afterbegin", '<svg aria-hidden="true" viewBox="0 0 24 24" stroke="currentColor" stroke-width="1.8" fill="none" stroke-linejoin="round"><path d="' + paths[i] + '"/></svg>');
  b.onclick = () => openPage(b.dataset.page);
});

$("refresh").onclick = () => { checkAlprHealth(); openPage(page); };
$("userMenuBtn").onclick = e => {
  e.stopPropagation();
  const dd = $("userDropdown");
  const open = dd.classList.toggle("hidden");
  $("userMenuBtn").setAttribute("aria-expanded", String(!open));
};
document.addEventListener("click", e => {
  const dd = $("userDropdown");
  if (dd && !dd.classList.contains("hidden") && !e.target.closest(".user-menu-wrap")) {
    dd.classList.add("hidden");
    $("userMenuBtn").setAttribute("aria-expanded", "false");
  }
});

async function openPage(name) {
  if (!me || (!admin() && ["users", "reports"].includes(name))) return;
  const seq = ++serial;
  page = name;

  document.querySelectorAll(".page").forEach(x => x.classList.toggle("hidden", x.id !== "page-" + name));
  document.querySelectorAll(".topnav button").forEach(x => x.classList.toggle("active", x.dataset.page === name));
  document.querySelectorAll(".mode-card").forEach(x => x.classList.toggle("active", x.dataset.mode === name));
  document.querySelectorAll(".pill-tab").forEach(x => x.classList.toggle("active", x.dataset.quick === name));

  const meta = PAGE_META[name] || { title: name, crumb: name, sub: "" };
  document.title = meta.crumb + " · Bãi Giữ Xe Thông Minh";

  try {
    if (["dashboard", "lots", "intake", "checkout", "rates"].includes(name)) {
      const [l, t, ln] = await Promise.all([api("/api/lots"), api("/api/vehicles/types"), api("/api/lanes")]);
      if (seq !== serial) return;
      lots = l;
      types = t;
      lanes = ln;
      const choices = lots.map(x => opt(x.lotId, x.name)).join("");
      $("lotFilter").innerHTML = opt("", "Tất cả bãi") + choices;
      $("typeFilter").innerHTML = opt("", "Tất cả loại xe") + types.map(x => opt(x.code, x.name)).join("");
      $("inLot").innerHTML = opt("", "Tự động chọn bãi phù hợp") + lots.filter(x => x.active).map(x => opt(x.lotId, x.name)).join("");
      syncIntakeLanes();
      syncCheckoutLanes();
    }
    if (name === "dashboard") {
      const d = await api("/api/dashboard");
      const free = lots.reduce((n, x) => n + (x.active ? x.free : 0), 0);
      $("capacity").textContent = "Hiện còn " + free + " vị trí trống có thể nhận xe";
      $("pct").textContent = d.occupancy + "%";
      $("stats").innerHTML = [
        ["Tổng vị trí", d.totalSlots],
        ["Xe đang gửi", d.activeTickets],
        ["Vị trí trống", d.free],
        ["Đang bảo trì", lots.reduce((n, x) => n + x.maintenance, 0)]
      ].map(([k, v]) => '<div class="stat"><span>' + k + '</span><b>' + v + '</b></div>').join("");
      $("lotSummary").innerHTML = table(
        ["Bãi xe", "Trạng thái", "Đang dùng", "Trống", "Bảo trì"],
        lots.map(x => [
          esc(x.name),
          badge(x.active, "Đang mở", "Tạm ngưng"),
          '<progress max="' + (x.total || 1) + '" value="' + x.used + '"></progress> ' + x.used + '/' + x.total,
          x.free,
          x.maintenance
        ])
      );
    }
    if (name === "lots") {
      $("lotTable").innerHTML = admin()
        ? table(
            ["Mã", "Tên bãi", "Địa điểm", "Tổng vị trí", "Trạng thái", ""],
            lots.map(x => [
              esc(x.code),
              esc(x.name),
              esc(x.location),
              '<strong>' + x.total + '</strong> <small class="muted">(trống ' + x.free + ')</small>',
              badge(x.active, "Đang mở", "Tạm ngưng"),
              '<div class="bar-actions">' + action("lots", x.lotId) + '<button type="button" class="btn-dark" onclick="editLotCapacity(' + x.lotId + ')">Chỉnh số vị trí</button></div>'
            ])
          )
        : "";
      renderLaneBoard();
      await loadSlots();
    }
    if (name === "users") { users = await api("/api/admin/users"); renderUsers(); }
    if (name === "tickets") { tickets = await api("/api/tickets/active"); renderTickets(); }
    if (name === "history") { await loadHistory(); }
    if (name === "rates") {
      rates = await api("/api/rates");
      if ($("rateNote")) {
        $("rateNote").textContent = admin()
          ? "Giá mới áp dụng cho vé tạo sau khi lưu."
          : "Bảng đơn giá gửi xe đang áp dụng theo từng loại phương tiện.";
      }
      const rateHeads = admin()
        ? ["Loại xe", "Đơn giá", "Từ ngày", "Đến ngày", ""]
        : ["Loại xe", "Đơn giá", "Từ ngày", "Đến ngày"];
      const visibleRates = admin() ? rates : rates.filter(x => x.active);
      $("rateTable").innerHTML = table(
        rateHeads,
        visibleRates.map(x => {
          const row = [
            esc(x.name),
            "<strong>" + money(x.amount) + "</strong> / " + esc(unitName(x.unit, x.step || 1)),
            date(x.start),
            x.end ? date(x.end) : badge(x.active, "Áp dụng", "Hết hạn")
          ];
          if (admin()) {
            row.push(
              x.active
                ? action("rates", x.id, "Đổi giá")
                : `<button type="button" class="btn-icon-del" title="Xóa mức giá cũ" aria-label="Xóa mức giá cũ" onclick="deleteOldRate(${x.id})">&times;</button>`
            );
          }
          return row;
        })
      );
    }
    if (name === "reports") {
      const d = await api("/api/reports/daily");
      $("report").innerHTML =
        '<div class="stats-grid" style="grid-template-columns:repeat(2,minmax(0,1fr));margin-bottom:16px">' +
        '<div class="stat"><span>Số vé đã thanh toán hôm nay</span><b>' + d.paidCount + '</b></div>' +
        '<div class="stat"><span>Tổng doanh thu hôm nay</span><b>' + money(d.revenue) + '</b></div></div>' +
        '<div class="sub-card"><h3>Lượt xe vào theo loại phương tiện</h3>' +
        table(["Loại xe", "Lượt vào hôm nay"], d.vehicleCounts.map(x => [esc(x.type), x.count])) + '</div>';
    }
  } catch (e) {
    toast(e.message);
  }
}

function action(key, id, label = "Sửa") {
  return `<button type="button" class="btn-outline" onclick="edit('${key}',${id})">${label}</button>`;
}

function renderUsers() {
  const s = $("searchUser").value.trim().toLowerCase();
  $("usersTable").innerHTML = table(
    ["Tài khoản", "Họ tên", "Vai trò", "Trạng thái", ""],
    users
      .filter(x => (x.username + " " + x.fullName).toLowerCase().includes(s))
      .map(x => [esc(x.username), esc(x.fullName), role(x.role), badge(x.active), x.username === me.username ? "Đang đăng nhập" : action("users", x.id)])
  );
}
$("searchUser").oninput = renderUsers;

function renderTickets() {
  const s = $("searchTicket").value.trim().toUpperCase();
  const matched = tickets.flatMap((x, i) =>
    (x.ticket + " " + x.identity).toUpperCase().includes(s)
      ? [[esc(x.ticket), '<strong>' + esc(x.identity) + '</strong>', esc(x.type), esc(x.lot), esc(x.slot), date(x.entry), '<div class="bar-actions"><button type="button" class="btn-dark" onclick="pay(' + i + ')">Trả xe</button><button type="button" class="btn-outline" onclick="openReconcile(' + i + ')">Giải phóng xe</button></div>']]
      : []
  );
  $("ticketCountLine").textContent = matched.length + " xe đang gửi";
  $("ticketTable").innerHTML = table(["Mã vé", "Biển số / Mã xe", "Loại xe", "Bãi", "Vị trí", "Giờ vào", ""], matched);
}

async function pay(i) {
  $("outTicket").value = tickets[i].ticket;
  $("checkoutMsg").textContent = "";
  $("checkoutPreview").innerHTML = "";
  await openPage("checkout");
  await previewCheckout();
}
$("searchTicket").oninput = renderTickets;

function parkingMap(rows) {
  const order = new Map([["XE_MAY", 0], ["XE_DAP", 1], ["O_TO", 2]]);
  const cmp = new Intl.Collator("vi", { numeric: true }).compare;
  const groups = new Map();
  for (const x of [...rows].sort((a, b) => cmp(a.lot, b.lot) || (order.get(a.type) ?? 3) - (order.get(b.type) ?? 3) || cmp(a.code, b.code))) {
    if (!groups.has(x.lotId)) groups.set(x.lotId, new Map());
    const lot = groups.get(x.lotId);
    if (!lot.has(x.type)) lot.set(x.type, []);
    lot.get(x.type).push(x);
  }
  function tile(x) {
    const used = x.status === "DANG_SU_DUNG", maint = x.status === "BAO_TRI";
    return '<div class="slot ' + (used ? "used" : maint ? "maint" : "") + '"><b>' + esc(x.code) + '</b><small>' + (used ? "Có xe" : maint ? "Bảo trì" : "Trống") + '</small>' +
      (admin() && !used ? action("slots", x.slotId, maint ? "Mở lại" : "Bảo trì") : "") + '</div>';
  }
  return [...groups.values()].map(lot => {
    const lines = [...lot.values()], all = lines.flat();
    const free = all.filter(x => x.status === "TRONG").length;
    return '<section class="parkBlock"><header><strong>' + esc(all[0].lotName) + '</strong><span>' + free + '/' + all.length + ' vị trí trống</span></header>' +
      lines.map(line => '<div class="parkRow"><div class="parkLabel">' + esc(line[0].typeName) + '</div><div class="parkCells">' + line.map(tile).join("") + '</div></div>').join("") + '</section>';
  }).join("") || "<p class='muted'>Chưa có vị trí phù hợp.</p>";
}

let slotSeq = 0;
async function loadSlots() {
  const seq = ++slotSeq, q = new URLSearchParams();
  if ($("lotFilter").value) q.set("lotId", $("lotFilter").value);
  if ($("typeFilter").value) q.set("type", $("typeFilter").value);
  try {
    const rows = await api("/api/slots?" + q);
    if (seq !== slotSeq) return;
    slots = rows;
    const free = rows.filter(x => x.status === "TRONG").length;
    $("slotSummaryLine").textContent = "Đang hiển thị " + rows.length + " vị trí (" + free + " vị trí trống).";
    $("slotGrid").innerHTML = parkingMap(slots);
  } catch (e) {
    toast(e.message);
  }
}

function edit(key, id = 0) {
  if (!admin()) return;
  const x = ({ users, lots, slots, rates })[key].find(r => (r.id ?? r.slotId ?? r.lotId) === id) || {};
  const input = (label, name, value = "", attrs = "required") => '<label>' + label + '<input name="' + name + '" value="' + esc(value) + '" ' + attrs + '></label>';
  const select = (label, name, choices) => '<label>' + label + '<select required name="' + name + '">' + choices + '</select></label>';
  const active = label => select(label, "active", opt(1, "Hoạt động") + opt(0, key === "lots" ? "Tạm ngưng" : "Tạm khóa"));
  const title = { users: "tài khoản", lots: "bãi xe", slots: "vị trí", rates: "đơn giá" };
  let html = "";
  $("heading").textContent = (id ? "Cập nhật " : "Thêm ") + title[key];
  if (key === "users") {
    html = input("Tên đăng nhập", "code", x.username, id ? "readonly" : "required minlength=3 maxlength=100") +
      input("Họ và tên", "name", x.fullName, "required maxlength=150") +
      select("Vai trò", "role", opt("NHAN_VIEN", "Nhân viên") + opt("QUAN_TRI_VIEN", "Quản trị viên")) +
      input(id ? "Mật khẩu mới (để trống nếu giữ nguyên)" : "Mật khẩu (tối thiểu 10 ký tự)", "password", "", "type=password autocomplete=new-password minlength=10 maxlength=128 " + (id ? "" : "required")) +
      active("Trạng thái");
  }
  if (key === "lots") {
    html = input("Mã bãi", "code", x.code, id ? "readonly" : "required maxlength=20") +
      input("Tên bãi", "name", x.name, "required maxlength=150") +
      input("Địa điểm", "location", x.location, "maxlength=250") +
      active("Trạng thái") + "<p class='muted small-note'>Bãi tạm ngưng vẫn cho trả xe đã nhận.</p>";
  }
  if (key === "slots") {
    html = id
      ? "<p>" + (x.status === "TRONG" ? "Chuyển sang bảo trì" : "Mở lại") + " vị trí <b>" + esc(x.code) + " · " + esc(x.lotName) + "</b>?</p>"
      : select("Bãi xe", "lotId", lots.map(l => opt(l.lotId, l.name)).join("")) +
        select("Loại xe", "type", types.map(t => opt(t.code, t.name)).join("")) +
        input("Mã vị trí", "code", "", "required maxlength=30");
  }
  if (key === "rates") {
    const curUnit = (x.unit || "GIO").toUpperCase();
    const curStep = x.step || 1;
    html = "<p>" + esc(x.name) + " · Giá hiện tại <b>" + money(x.amount) + " / " + esc(unitName(curUnit, curStep)) + "</b></p>" +
      input("Đơn giá mới (đồng)", "amount", x.amount, "type=number min=0 step=1 max=9999999999 required") +
      select("Kiểu tính tiền", "unit",
        opt("GIO", "Theo chu kỳ Giờ") +
        opt("PHUT", "Theo chu kỳ Phút") +
        opt("GIAY", "Theo chu kỳ Giây") +
        opt("NGAY", "Theo chu kỳ Ngày (24 giờ)") +
        opt("MOC_0H", "Theo ngày lịch (qua 00:00 mỗi ngày)")) +
      '<div id="stepWrap">' + input("Số đơn vị mỗi chu kỳ", "step", curStep, "type=number min=1 max=10000 step=1 required") + '</div>';
  }
  $("fields").innerHTML = html;
  $("formError").textContent = "";
  const f = $("editor");
  if (f.elements.active) f.elements.active.value = x.active === false ? "0" : "1";
  if (x.role) f.elements.role.value = x.role;
  if (f.elements.unit) { f.elements.unit.value = (x.unit || "GIO").toUpperCase(); const syncStep = () => { const sw = $("stepWrap"); if (sw) sw.classList.toggle("hidden", f.elements.unit.value === "MOC_0H"); }; f.elements.unit.onchange = syncStep; syncStep(); }
  $("modal").showModal();
  f.onsubmit = async e => {
    e.preventDefault();
    const data = { id, ...Object.fromEntries(new FormData(f)) };
    if ("active" in data) data.active = data.active === "1";
    if (key === "slots" && id) data.active = x.status === "BAO_TRI";
    if (data.lotId) data.lotId = Number(data.lotId);
    if (key === "rates") { data.type = x.type; data.amount = Number(data.amount); data.unit = data.unit || "GIO"; data.step = data.unit === "MOC_0H" ? 1 : Math.max(1, Number(data.step || 1)); }
    $("save").disabled = true;
    try {
      await post("/api/admin/" + key, data);
      $("modal").close();
      toast("Đã lưu thay đổi.");
      await openPage(page);
    } catch (e) {
      $("formError").textContent = e.message;
    } finally {
      $("save").disabled = false;
    }
  };
}


async function editLotCapacity(lotId) {
  if (!admin()) return;
  const lot = lots.find(l => l.lotId === lotId);
  if (!lot) return;
  try {
    const lotSlots = await api("/api/slots?lotId=" + lotId);
    const countType = code => lotSlots.filter(s => s.type === code).length;
    const xm = countType("XE_MAY"), xd = countType("XE_DAP"), oto = countType("O_TO");
    $("heading").textContent = "Chỉnh tổng vị trí · " + lot.name;
    $("fields").innerHTML =
      '<p class="muted small-note">Tổng hiện tại: <b>' + lotSlots.length + ' vị trí</b>. Tăng số lượng sẽ tự tạo thêm vị trí mới; giảm chỉ xóa các vị trí trống chưa phát sinh vé.</p>' +
      '<label>Số vị trí Xe máy<input name="xeMay" type="number" min="0" max="500" step="1" value="' + xm + '" required></label>' +
      '<label>Số vị trí Xe đạp<input name="xeDap" type="number" min="0" max="500" step="1" value="' + xd + '" required></label>' +
      '<label>Số vị trí Ô tô<input name="oTo" type="number" min="0" max="500" step="1" value="' + oto + '" required></label>';
    $("formError").textContent = "";
    const f = $("editor");
    $("modal").showModal();
    f.onsubmit = async e => {
      e.preventDefault();
      const raw = Object.fromEntries(new FormData(f));
      $("save").disabled = true;
      try {
        const res = await post("/api/admin/lot-capacity", {
          lotId,
          xeMay: Number(raw.xeMay),
          xeDap: Number(raw.xeDap),
          oTo: Number(raw.oTo)
        });
        $("modal").close();
        toast(res.message || "Đã cập nhật tổng số vị trí.");
        await openPage(page);
      } catch (err) {
        $("formError").textContent = err.message;
      } finally {
        $("save").disabled = false;
      }
    };
  } catch (e) {
    toast(e.message);
  }
}

function buildTicketCard(d) {
  const qr = (typeof d.qrSvg === "string" && d.qrSvg.trim().startsWith("<svg")) ? '<div class="qr-box">' + d.qrSvg + '</div>' : "";
  return '<div class="ticket-card"><h3>PHIẾU GỬI XE · NTU SMART PARKING</h3>' + qr +
    '<div class="invoice-grid">' +
    '<span>Mã vé</span><b>' + esc(d.ticketCode) + '</b>' +
    (d.vehicle ? '<span>Biển số / Mã xe</span><b>' + esc(d.vehicle) + '</b>' : '') +
    (d.vehicleType ? '<span>Loại xe</span><span>' + esc(d.vehicleType) + '</span>' : '') +
    (d.lotName ? '<span>Bãi xe</span><span>' + esc(d.lotName) + '</span>' : '') +
    '<span>Vị trí</span><b>' + esc(d.slotCode) + '</b>' +
    (d.entryTime ? '<span>Giờ vào</span><span>' + esc(date(d.entryTime)) + '</span>' : '') +
    (d.hourlyRate != null ? '<span>Đơn giá</span><span>' + esc(money(d.hourlyRate)) + '/' + esc(d.unitLabel || 'giờ') + '</span>' : '') +
    '</div><div class="ticket-actions no-print"><button type="button" class="btn-outline print-btn">In phiếu vé</button></div></div>';
}

function buildReceiptCard(d) {
  return '<div class="ticket-card"><h3>BIÊN LAI THANH TOÁN · NTU SMART PARKING</h3><div class="invoice-grid">' +
    '<span>Mã vé</span><b>' + esc(d.ticket) + '</b>' +
    (d.identity ? '<span>Biển số / Mã xe</span><b>' + esc(d.identity) + '</b>' : '') +
    (d.vehicleType ? '<span>Loại xe</span><span>' + esc(d.vehicleType) + '</span>' : '') +
    (d.lotName || d.slotCode ? '<span>Vị trí</span><span>' + esc((d.lotName ? d.lotName + " · " : "") + (d.slotCode ?? "")) + '</span>' : '') +
    (d.entryTime ? '<span>Giờ vào</span><span>' + esc(date(d.entryTime)) + '</span>' : '') +
    (d.exitTime ? '<span>Giờ ra</span><span>' + esc(date(d.exitTime)) + '</span>' : '') +
    '<span>Thời gian tính phí</span><span>' + esc(d.billUnits ?? d.hours) + ' ' + esc(d.unitLabel || 'giờ') + (d.seconds ? ' (' + esc(d.seconds) + ' giây)' : '') + '</span>' +
    (d.paymentMethod ? '<span>Thanh toán</span><span>' + esc(d.paymentMethod) + '</span>' : '') +
    '</div><div class="invoice-total"><span>Tổng tiền đã thu</span><b>' + esc(money(d.amount)) + '</b></div>' +
    '<div class="ticket-actions no-print"><button type="button" class="btn-outline print-btn">In biên lai</button></div></div>';
}

async function callAlprScan(file) {
  const fd = new FormData();
  fd.append("image", file);
  const tk = await api("/api/token");
  return await api("/api/ocr", {
    method: "POST",
    headers: { "RequestVerificationToken": tk.token },
    body: fd
  });
}

function renderCandidates(d) {
  const seen = new Set();
  const list = [];
  if (d.plateText) { seen.add(d.plateText); list.push(d.plateText); }
  for (const p of (d.dualCandidates || [])) {
    if (p && !seen.has(p)) { seen.add(p); list.push(p); }
  }
  for (const c of (d.topCandidates || [])) {
    const p = c?.plate || c;
    if (p && !seen.has(p)) { seen.add(p); list.push(p); }
  }
  if (list.length <= 1) {
    $("candidateWrap").classList.add("hidden");
    $("candidateList").innerHTML = "";
    return;
  }
  $("candidateList").innerHTML = list.slice(0, 6).map(p =>
    '<button type="button" class="cand-chip" data-plate="' + esc(p) + '">' + esc(p) + '</button>'
  ).join("");
  $("candidateList").querySelectorAll(".cand-chip").forEach(btn => {
    btn.onclick = () => {
      $("identity").value = btn.dataset.plate;
      toast("Đã chọn biển số: " + btn.dataset.plate);
    };
  });
  $("candidateWrap").classList.remove("hidden");
}

async function previewCheckout() {
  const q = $("outTicket").value.trim();
  $("checkoutMsg").textContent = "";
  if (!q) {
    $("checkoutMsg").textContent = "Vui lòng nhập mã vé hoặc biển số trước khi tra cứu.";
    return;
  }
  $("previewBtn").disabled = true;
  try {
    const d = await api("/api/checkout/preview?query=" + encodeURIComponent(q));
    syncCheckoutLanes(d.lotId);
    $("checkoutPreview").innerHTML =
      '<div class="invoice-box"><h3>Thông tin tạm tính</h3><div class="invoice-grid">' +
      '<span>Mã vé</span><b>' + esc(d.ticketCode) + '</b>' +
      '<span>Biển số / Mã xe</span><b>' + esc(d.identity) + '</b>' +
      '<span>Loại xe</span><span>' + esc(d.vehicleType) + '</span>' +
      '<span>Vị trí</span><span>' + esc(d.lotName) + ' · ' + esc(d.slotCode) + (d.entryLane ? ' (' + esc(d.entryLane) + ')' : '') + '</span>' +
      '<span>Giờ vào</span><span>' + esc(date(d.entryTime)) + '</span>' +
      '<span>Thời gian tính phí</span><span>' + esc(d.billUnits ?? d.hours) + ' ' + esc(d.unitLabel || 'giờ') + (d.seconds ? ' (' + esc(d.seconds) + ' giây)' : '') + '</span>' +
      '<span>Đơn giá</span><span>' + esc(money(d.hourlyRate)) + '/' + esc(d.unitLabel || 'giờ') + '</span>' +
      '</div><div class="invoice-total"><span>Số tiền cần thu</span><b>' + esc(money(d.amount)) + '</b></div></div>';
  } catch (e) {
    $("checkoutMsg").textContent = e.message;
  } finally {
    $("previewBtn").disabled = false;
  }
}

$("lotFilter").onchange = loadSlots;
$("typeFilter").onchange = loadSlots;

$("inType").onchange = () => {
  const bike = $("inType").value === "XE_DAP";
  $("photoArea").classList.toggle("hidden", bike);
  $("candidateWrap").classList.add("hidden");
  $("identityLabel").textContent = bike ? "Mã xe đạp" : "Biển số (có thể sửa tay)";
  $("identity").value = "";
  $("identity").placeholder = bike ? "XD-000001" : "VD: 79N2-123.45 hoặc bấm Quét biển số";
};

$("photo").onchange = () => {
  chosenImage = $("photo").files[0] || null;
  $("alprVisuals").classList.add("hidden");
  $("candidateWrap").classList.add("hidden");
  $("ocrMeta").textContent = "";
  if (chosenImage) {
    $("photoPreview").src = URL.createObjectURL(chosenImage);
    $("photoPreview").classList.remove("hidden");
    $("previewPlaceholder").classList.add("hidden");
  } else {
    $("photoPreview").classList.add("hidden");
    $("previewPlaceholder").classList.remove("hidden");
  }
};

$("ocrBtn").onclick = async () => {
  if (!chosenImage) {
    $("intakeMsg").textContent = "Vui lòng chọn ảnh biển số trước.";
    return;
  }
  const currentFile = chosenImage;
  $("intakeMsg").textContent = "";
  $("ocrMeta").textContent = "Đang nhận diện biển số...";
  $("ocrBtn").disabled = true;
  try {
    const d = await callAlprScan(currentFile);
    if ($("inType").value === "XE_DAP" || chosenImage !== currentFile) return;

    if (d.cropImageBase64 || d.annotatedImageBase64) {
      $("previewPlaceholder").classList.add("hidden");
      if (d.cropImageBase64) $("cropPreview").src = "data:image/jpeg;base64," + d.cropImageBase64;
      if (d.annotatedImageBase64) {
        $("annotatedPreview").src = "data:image/jpeg;base64," + d.annotatedImageBase64;
        $("photoPreview").classList.add("hidden");
      }
      $("alprVisuals").classList.remove("hidden");
    }

    if (!d.success) {
      $("ocrMeta").textContent = "";
      $("intakeMsg").textContent = d.message || "Không đọc được biển số từ ảnh.";
      return;
    }

    $("identity").value = d.plateText;
    if (d.suggestedVehicleType && $("inType").value !== d.suggestedVehicleType) {
      $("inType").value = d.suggestedVehicleType;
    }
    const conf = d.confidencePercent != null ? d.confidencePercent : (d.confidence * 100).toFixed(1);
    const ms = d.latencyMs != null ? " · " + d.latencyMs + " ms" : "";
    $("ocrMeta").textContent = "Độ tin cậy: " + conf + "%" + ms;
    renderCandidates(d);
    toast("Đã quét biển số: " + d.plateText);
  } catch (e) {
    $("ocrMeta").textContent = "";
    $("intakeMsg").textContent = e.message;
  } finally {
    $("ocrBtn").disabled = false;
  }
};

$("intakeBtn").onclick = async () => {
  $("ticketResult").textContent = "";
  $("intakeMsg").textContent = "";
  $("intakeBtn").disabled = true;
  try {
    const d = await post("/api/intake", {
      type: $("inType").value,
      identity: $("identity").value,
      lotId: $("inLot").value ? Number($("inLot").value) : null,
      laneId: $("inLane") && $("inLane").value ? Number($("inLane").value) : null
    });
    const card = buildTicketCard(d);
    $("ticketResult").innerHTML = `<div class="success">Tạo vé thành công: <b>${esc(d.ticketCode)}</b> · Vị trí ${esc(d.slotCode)}</div>` + card;
    const btn = $("ticketResult").querySelector(".print-btn");
    if (btn) btn.onclick = () => printCard(card);
    $("identity").value = "";
    $("candidateWrap").classList.add("hidden");
  } catch (e) {
    $("intakeMsg").textContent = e.message;
  } finally {
    $("intakeBtn").disabled = false;
  }
};

$("outPhoto").onchange = async () => {
  const f = $("outPhoto").files[0];
  if (!f) return;
  $("outOcrStatus").textContent = "Đang quét biển số xe ra...";
  $("checkoutMsg").textContent = "";
  try {
    const d = await callAlprScan(f);
    if (!d.success) {
      $("outOcrStatus").textContent = "";
      $("checkoutMsg").textContent = d.message || "Không đọc được biển số từ ảnh.";
      return;
    }
    $("outTicket").value = d.plateText;
    $("outOcrStatus").textContent = "Đã quét: " + d.plateText + " (" + (d.confidencePercent ?? (d.confidence * 100).toFixed(1)) + "%)";
    await previewCheckout();
  } catch (e) {
    $("outOcrStatus").textContent = "";
    $("checkoutMsg").textContent = e.message;
  } finally {
    $("outPhoto").value = "";
  }
};

$("previewBtn").onclick = previewCheckout;
$("outTicket").oninput = () => {
  $("checkoutPreview").innerHTML = '<div class="sub-card empty-preview">Bấm <strong>Tra cứu &amp; tính tiền trước</strong> để xem số tiền cần thu.</div>';
};
$("outTicket").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); previewCheckout(); } };

$("checkoutBtn").onclick = async () => {
  $("checkoutMsg").textContent = "";
  $("checkoutBtn").disabled = true;
  try {
    const d = await post("/api/checkout", {
      ticketCode: $("outTicket").value,
      paymentMethod: $("payMethod").value,
      laneId: $("outLane") && $("outLane").value ? Number($("outLane").value) : null
    });
    const card = buildReceiptCard(d);
    $("checkoutPreview").innerHTML = `<div class="success">Đã trả xe. Số tiền: <b>${Number(d.amount).toLocaleString("vi-VN")} VNĐ</b> · ${d.billUnits ?? d.hours} ${esc(d.unitLabel || "giờ")}</div>` + card;
    const btn = $("checkoutPreview").querySelector(".print-btn");
    if (btn) btn.onclick = () => printCard(card);
    $("outTicket").value = "";
    $("outOcrStatus").textContent = "";
  } catch (e) {
    $("checkoutMsg").textContent = e.message;
  } finally {
    $("checkoutBtn").disabled = false;
  }
};


const statusPill = st => {
  if (st === "DANG_GUI") return '<span class="badge info">Đang gửi</span>';
  if (st === "DA_TRA") return '<span class="badge">Đã trả</span>';
  return '<span class="badge maint">Hiệu chỉnh đóng</span>';
};

const reconcileLabel = t => {
  if (t === "XE_RA_KHONG_QUET") return "Xe ra quên quẹt";
  if (t === "DIEU_CHINH_THU_CONG") return "Xe bỏ lại / tồn bãi";
  return "Đồng bộ sai lệch";
};

let histSeq = 0;
async function loadHistory() {
  const seq = ++histSeq;
  const q = new URLSearchParams();
  if ($("historyStatus")?.value) q.set("status", $("historyStatus").value);
  if ($("searchHistory")?.value.trim()) q.set("search", $("searchHistory").value.trim());
  if ($("historyDate")?.value) q.set("date", $("historyDate").value);
  try {
    const rows = await api("/api/tickets/history?" + q);
    if (seq !== histSeq) return;
    $("historyCountLine").textContent = rows.length + " lượt";
    $("historyTable").innerHTML = table(
      ["Mã vé", "Biển số / Mã xe", "Loại xe", "Bãi · Vị trí", "Giờ vào", "Giờ ra", "Trạng thái", "Thanh toán / Ghi chú"],
      rows.map(x => {
        const detail = x.status === "DA_TRA"
          ? '<div class="cell-note">' + (x.amount != null ? '<strong>' + money(x.amount) + '</strong> · ' + esc(x.paymentMethod || "") : "Đã thanh toán") + '</div>'
          : (x.status === "DANG_GUI"
              ? `<button type="button" class="btn-outline" onclick="openReconcileByData('${esc(x.ticket)}','${esc(x.identity)}','${esc(x.lot)}','${esc(x.slot)}')">Giải phóng xe</button>`
              : '<div class="cell-note">' + (x.note ? '<span class="muted">' + esc(x.note) + '</span>' : "—") + '</div>');
        return [
          esc(x.ticket),
          '<strong>' + esc(x.identity) + '</strong>',
          esc(x.type),
          esc(x.lot) + " · <b>" + esc(x.slot) + "</b>" + ((x.entryLane || x.exitLane) ? '<div class="lane-meta">' + [x.entryLane ? "Vào: " + esc(x.entryLane) : "", x.exitLane ? "Ra: " + esc(x.exitLane) : ""].filter(Boolean).join(" · ") + "</div>" : ""),
          date(x.entryTime),
          x.exitTime ? date(x.exitTime) : "—",
          statusPill(x.status),
          detail
        ];
      })
    );


  } catch (e) {
    toast(e.message);
  }
}

function openReconcile(i) {
  const t = tickets[i];
  if (!t) return;
  openReconcileByData(t.ticket, t.identity, t.lot, t.slot);
}

function openReconcileByData(ticketCode, identity, lot, slot) {
  const t = { ticket: ticketCode, identity, lot, slot };
  $("heading").textContent = "Hiệu chỉnh đóng vé · " + t.identity;
  $("fields").innerHTML =
    '<p class="muted small-note">Mã vé: <b>' + esc(t.ticket) + '</b> · Vị trí: <b>' + esc(t.lot) + ' · ' + esc(t.slot) + '</b><br>Dùng khi xe đã ra ngoài nhưng quên quẹt, hoặc xe bỏ lại dài ngày cần đóng vé giải phóng chỗ trống (không tạo hóa đơn thu tiền).</p>' +
    '<label>Trường hợp xử lý<select name="type" required>' +
      '<option value="XE_RA_KHONG_QUET">Xe ra quên quẹt / không quẹt thẻ</option>' +
      '<option value="DIEU_CHINH_THU_CONG">Xe bỏ lại / vứt dài ngày (chuyển kho &amp; giải phóng chỗ)</option>' +
      '<option value="DONG_BO_VI_TRI">Sai lệch số đếm — đồng bộ lại vị trí trống</option>' +
    '</select></label>' +
    '<label>Ghi chú thêm (không bắt buộc)<input name="reason" maxlength="300" placeholder="Có thể bỏ trống hoặc ghi chú ngắn..."></label>';
  $("formError").textContent = "";
  const f = $("editor");
  $("modal").showModal();
  f.onsubmit = async e => {
    e.preventDefault();
    const raw = Object.fromEntries(new FormData(f));
    $("save").disabled = true;
    try {
      const res = await post("/api/tickets/reconcile", {
        ticketCode: t.ticket,
        type: raw.type,
        reason: raw.reason
      });
      $("modal").close();
      toast(res.message || "Đã hiệu chỉnh đóng vé thành công.");
      await openPage(page);
    } catch (err) {
      $("formError").textContent = err.message;
    } finally {
      $("save").disabled = false;
    }
  };
}

let histTimer;
if ($("searchHistory")) $("searchHistory").oninput = () => { clearTimeout(histTimer); histTimer = setTimeout(loadHistory, 250); };
if ($("historyStatus")) $("historyStatus").onchange = loadHistory;
if ($("historyDate")) $("historyDate").onchange = loadHistory;

boot();

async function deleteOldRate(id) {
  try {
    await post("/api/admin/rates/delete", { id });
    toast("Đã xóa mức giá cũ.");
    await openPage("rates");
  } catch (e) {
    toast(e.message);
  }
}


function syncIntakeLanes() {
  const sel = $("inLane");
  if (!sel) return;
  const lotId = $("inLot") && $("inLot").value ? Number($("inLot").value) : 0;
  const list = lanes.filter(x => x.direction === "VAO" && x.active && (!lotId || x.lotId === lotId));
  const prev = sel.value;
  sel.innerHTML = opt("", "Tự động chọn luồng vào") +
    list.map(x => opt(x.id, lotId ? x.name : (x.lotName + " · " + x.name))).join("");
  if (prev && list.some(x => String(x.id) === String(prev))) sel.value = prev;
  else if (lotId && list.length) sel.value = String(list[0].id);
}

function syncCheckoutLanes(lotId = 0) {
  const sel = $("outLane");
  if (!sel) return;
  const list = lanes.filter(x => x.direction === "RA" && x.active && (!lotId || x.lotId === lotId));
  const prev = sel.value;
  sel.innerHTML = opt("", "Tự động chọn luồng ra") +
    list.map(x => opt(x.id, lotId ? x.name : (x.lotName + " · " + x.name))).join("");
  if (prev && list.some(x => String(x.id) === String(prev))) sel.value = prev;
  else if (lotId && list.length) sel.value = String(list[0].id);
}

if ($("inLot")) $("inLot").onchange = syncIntakeLanes;

function renderLaneBoard() {
  const el = $("laneBoard");
  if (!el) return;
  if (!lots.length) {
    el.innerHTML = "<p class='muted'>Chưa có bãi xe nào.</p>";
    return;
  }
  const pill = x =>
    '<span class="lane-pill ' + (x.direction === "VAO" ? "lane-in" : "lane-out") + '">' +
    '<span>' + esc(x.name) + '</span>' +
    (admin() ? '<button type="button" class="lane-del" title="Xóa luồng" aria-label="Xóa luồng" onclick="deleteLane(' + x.id + ')">&times;</button>' : '') +
    '</span>';

  el.innerHTML = lots.map(lot => {
    const lotLanes = lanes.filter(x => x.lotId === lot.lotId);
    const ins = lotLanes.filter(x => x.direction === "VAO");
    const outs = lotLanes.filter(x => x.direction === "RA");
    return '<div class="lane-lot-card">' +
      '<div class="lane-lot-head">' +
        '<div><strong>' + esc(lot.name) + '</strong><small class="muted"> · ' + ins.length + ' luồng vào, ' + outs.length + ' luồng ra</small></div>' +
        (admin() ? '<button type="button" class="btn-outline" onclick="openAddLane(' + lot.lotId + ')">+ Thêm luồng</button>' : '') +
      '</div>' +
      '<div class="lane-groups">' +
        '<div class="lane-group"><span class="lane-group-label">Luồng vào</span><div class="lane-pills">' +
          (ins.length ? ins.map(pill).join("") : '<span class="muted small-note">Chưa có luồng vào</span>') +
        '</div></div>' +
        '<div class="lane-group"><span class="lane-group-label">Luồng ra</span><div class="lane-pills">' +
          (outs.length ? outs.map(pill).join("") : '<span class="muted small-note">Chưa có luồng ra</span>') +
        '</div></div>' +
      '</div>' +
    '</div>';
  }).join("");
}

function openAddLane(defaultLotId = 0) {
  if (!admin()) return;
  const lotChoices = lots.map(l => opt(l.lotId, l.name)).join("");
  $("heading").textContent = "Thêm luồng kiểm soát";
  $("fields").innerHTML =
    '<label>Bãi giữ xe<select name="lotId" required>' + lotChoices + '</select></label>' +
    '<label>Chiều phân luồng<select name="direction" required>' +
      '<option value="VAO">Luồng vào</option>' +
      '<option value="RA">Luồng ra</option>' +
    '</select></label>' +
    '<label>Tên luồng<input name="name" required maxlength="80" placeholder="VD: Luồng vào 3 hoặc Cổng ra B"></label>';
  $("formError").textContent = "";
  const f = $("editor");
  if (defaultLotId) f.elements.lotId.value = String(defaultLotId);
  $("modal").showModal();
  f.onsubmit = async e => {
    e.preventDefault();
    const raw = Object.fromEntries(new FormData(f));
    $("save").disabled = true;
    try {
      await post("/api/admin/lanes", {
        lotId: Number(raw.lotId),
        direction: raw.direction,
        name: raw.name
      });
      $("modal").close();
      toast("Đã thêm luồng mới.");
      await openPage("lots");
    } catch (err) {
      $("formError").textContent = err.message;
    } finally {
      $("save").disabled = false;
    }
  };
}

async function deleteLane(id) {
  if (!admin()) return;
  try {
    await post("/api/admin/lanes/delete", { id });
    toast("Đã xóa luồng.");
    await openPage("lots");
  } catch (e) {
    toast(e.message);
  }
}
