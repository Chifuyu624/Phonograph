// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
const icon = (() => {
  const paths = {
    pencil:'M15 5l4 4M4 20l5-1L21 7a2.83 2.83 0 0 0-4-4L5 15l-1 5Z',
    info:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0ZM12 11v6M12 7v.25',
    spark:'M10 4c.9 6.2 2.8 8.1 9 9-6.2.9-8.1 2.8-9 9-.9-6.2-2.8-8.1-9-9 6.2-.9 8.1-2.8 9-9ZM19 1.8V8m-3.1-3.1h6.2M4 2v3M2.5 3.5h3',
    genre:'M12 3 2 8l10 5 10-5-10-5ZM2 12l10 5 10-5M2 16l10 5 10-5',
    adjust:'M3 6h3m4 0h11M6 6a2 2 0 1 0 4 0 2 2 0 1 0-4 0ZM3 12h11m4 0h3m-7 0a2 2 0 1 0 4 0 2 2 0 1 0-4 0ZM3 18h5m4 0h9M8 18a2 2 0 1 0 4 0 2 2 0 1 0-4 0Z',
    merge:'M5 20v-3c0-4 7-4 7-9V3m-4 4 4-4 4 4m3 13v-3c0-2-1-3-3-4.2',
    minus:'M5 12h14',
    photo:'M5 3.5h14a2 2 0 0 1 2 2v13a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-13a2 2 0 0 1 2-2ZM3 17l5-5 4 4 4-5 5 5M11 8a1.5 1.5 0 1 1-3 0 1.5 1.5 0 0 1 3 0',
    mini:'M5 4h14q2 0 2 2v12q0 2-2 2H5q-2 0-2-2V6q0-2 2-2Zm7 8h6v5h-6Z',
    expand:'M4 10V4h6M4 4l7 7m9 3v6h-6m6 0-7-7',
    pin:'M8 3h8m-7 0-1 8-3 3v1h14v-1l-3-3-1-8m-3 12v6',
    lyrics:'M5 3.5h14a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2h-8L6 21v-3.5H5a2 2 0 0 1-2-2v-10a2 2 0 0 1 2-2ZM7.5 8.5h9m-9 4h6',
    home:'M3 10 12 2.7 21 10v9a2 2 0 0 1-2 2h-4.5v-7h-5v7H5a2 2 0 0 1-2-2Z',
    search:'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0Zm-2 5 6 6',
    wave:'M3 10v4m4.5-8v12M12 2v20m4.5-15v10M21 9v6',
    clock:'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0ZM12 6v6l4 2',
    note:'M9 18V5l11-2v13M9 9l11-2M9 18a3.2 2.65 -16 1 1-6.3 1.1A3.2 2.65 -16 1 1 9 18Zm11-2a3.2 2.65 -16 1 1-6.3 1.1A3.2 2.65 -16 1 1 20 16Z',
    album:'M21.5 12a9.5 9.5 0 1 1-19 0 9.5 9.5 0 1 1 19 0ZM15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM5.8 11A6.5 6.5 0 0 1 11 5.8M18.2 13a6.5 6.5 0 0 1-5.2 5.2',
    artist:'M16.3 7.2a4.3 4.3 0 1 1-8.6 0 4.3 4.3 0 1 1 8.6 0ZM4 21c0-9 16-9 16 0Z',
    settings:'M9 4l1-2h4l1 2 2 1 2-.2 2.2 3.6-1.5 2v3l1.5 2-2.2 3.7-2-.3-2 1-1 2.2h-4l-1-2.2-2-1-2 .3-2.2-3.7 1.5-2v-3l-1.5-2L5 4.8l2 .2ZM15.6 12a3.6 3.6 0 1 1-7.2 0 3.6 3.6 0 0 1 7.2 0Z',
    plus:'M5 12h14M12 5v14', close:'M6 6l12 12M18 6 6 18', check:'M4 12l5 5L20 6',
    queue:'M3 5h18M3 12h18M3 19h18', list:'M3 5h13M3 11h9M3 17h6M17 18V9l4-1m-4 10a2.6 2.3 0 1 1-5.2 0 2.6 2.3 0 1 1 5.2 0Z',
    heart:'M12 21C9 18.5 2.5 14 2.5 8.5A5.3 5.3 0 0 1 12 5.3a5.3 5.3 0 0 1 9.5 3.2C21.5 14 15 18.5 12 21Z',
    star:'m12 2 3.1 6.45 7.1 1-5.1 5 1.2 7.05L12 18.15 5.7 21.5l1.2-7.05-5.1-5 7.1-1Z',
    append:'M3 5h17M3 11h10M3 17h7m8-4v9m-4.5-4.5h9',
    grip:'M9 5h.1M15 5h.1M9 12h.1M15 12h.1M9 19h.1M15 19h.1',
    back:'M15 5l-7 7 7 7', forward:'M9 5l7 7-7 7', up:'M5 15l7-7 7 7', down:'M5 9l7 7 7-7',
    repeat:'M16 2l4 4-4 4M20 6H7a4 4 0 0 0-4 4v3m5 9-4-4 4-4M4 18h13a4 4 0 0 0 4-4v-3',
    shuffle:'M3 6h2c6 0 8 12 13 12h3m-3-3 3 3-3 3M3 18h2c2 0 3-1 5-4m4-5c1.5-2 2.5-3 4-3h3m-3-3 3 3-3 3',
    refresh:'M21 10a9 9 0 1 0-.6 6M21 4v6h-6',
    volume:'M3 9h4l5-4v14l-5-4H3ZM16 9q3 3 0 6m3-9q6 6 0 12',
    quiet:'M3 9h4l5-4v14l-5-4H3ZM16 9q3 3 0 6',
    muted:'M3 9h4l5-4v14l-5-4H3ZM16 9.5l5 5m0-5-5 5',
    remove:'M3 6h18M9 6V3h6v3m-9 1 1 14h10l1-14m-8 3v7m4-7v7',
    play:'M6 3.8Q6 2 7.6 3l13 8q1.5 1 0 2l-13 8Q6 22 6 20Z',
    pause:'M5 3h5v18H5zm9 0h5v18h-5z',
    prev:'M3 5h2v14H3zm2 7L20 3v18z',next:'M21 5h-2v14h2zm-2 7L4 3v18z',
    more:'M6 12a1.8 1.8 0 1 1-3.6 0A1.8 1.8 0 1 1 6 12Zm7.8 0a1.8 1.8 0 1 1-3.6 0 1.8 1.8 0 1 1 3.6 0zm7.8 0a1.8 1.8 0 1 1-3.6 0 1.8 1.8 0 1 1 3.6 0z'
  };
  return name => {
    const solid = ['play','pause','prev','next','more'].includes(name);
    return '<svg aria-hidden="true" viewBox="0 0 24 24" fill="'+(solid?'currentColor':'none')+
      '" stroke="'+(solid?'none':'currentColor')+'" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round"><path d="'+paths[name]+'"/></svg>';
  };
})();
document.querySelectorAll('[data-icon]').forEach(el => el.insertAdjacentHTML('afterbegin',icon(el.dataset.icon)));
