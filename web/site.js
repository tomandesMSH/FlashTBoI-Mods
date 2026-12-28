// Both parts are extras: without JavaScript or GitHub the page has everything it needs.
{
  // the movie: a click on the timeline shows that mod's picture, a click on the picture goes to the mod
  const img = document.getElementById("movie-img"), link = document.getElementById("movie-link");
  const title = document.getElementById("movie-title"), frames = document.querySelectorAll("#timeline a");
  for (const frame of frames) {
    frame.addEventListener("click", e => {
      e.preventDefault();
      const mod = document.querySelector(frame.hash), shot = mod.querySelector("img");
      for (const f of frames) f.removeAttribute("aria-current");
      frame.setAttribute("aria-current", "true");
      img.src = shot.src;
      img.alt = shot.alt;
      link.href = frame.hash;
      title.textContent = mod.querySelector("h3").textContent;
    });
  }

  // versions from the GitHub API, kept for this visit; the texts in the page stay when it doesn't answer
  const version = async repo => {
    const key = "version " + repo;
    try {
      const known = sessionStorage.getItem(key);
      if (known) return known;
    } catch {}
    const r = await fetch(`https://api.github.com/repos/tomandesMSH/${repo}/releases/latest`);
    if (!r.ok) throw new Error(r.status);
    const tag = String((await r.json()).tag_name).replace(/^v/, "");
    try { sessionStorage.setItem(key, tag); } catch {}
    return tag;
  };
  for (const el of document.querySelectorAll("[data-repo]")) {
    version(el.dataset.repo).then(v => {
      el.textContent = el.tagName === "DD" ? v : "Version " + v;
    }).catch(() => {});
  }
}
