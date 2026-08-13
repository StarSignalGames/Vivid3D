(function () {
  const search = document.getElementById("doc-search");
  const links = Array.from(document.querySelectorAll(".nav-section a[data-search]"));
  const toggle = document.getElementById("nav-toggle");
  const sidebar = document.querySelector(".sidebar");

  if (search && links.length) {
    search.addEventListener("input", () => {
      const q = search.value.trim().toLowerCase();
      links.forEach((a) => {
        const hay = (a.getAttribute("data-search") || a.textContent || "").toLowerCase();
        a.hidden = q.length > 0 && !hay.includes(q);
      });
    });
  }

  if (toggle && sidebar) {
    toggle.addEventListener("click", () => sidebar.classList.toggle("open"));
    document.addEventListener("click", (e) => {
      if (!sidebar.classList.contains("open")) return;
      if (sidebar.contains(e.target) || toggle.contains(e.target)) return;
      sidebar.classList.remove("open");
    });
  }

  const path = location.pathname.replace(/\\/g, "/");
  document.querySelectorAll(".nav-section a").forEach((a) => {
    const href = a.getAttribute("href");
    if (!href) return;
    const resolved = new URL(href, location.href).pathname.replace(/\\/g, "/");
    if (resolved === path || path.endsWith("/" + href.replace(/^\.\.\//, "").replace(/^\.\//, ""))) {
      a.classList.add("active");
    }
  });
})();
