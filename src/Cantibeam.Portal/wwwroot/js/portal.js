// Small progressive enhancements; the portal works without them.

// The account menu (a <details> element) closes on a click outside it, after choosing an item, and on Escape,
// which also returns the focus to the menu button.
(() => {
  const openMenus = () => document.querySelectorAll('details.user-menu[open]');

  document.addEventListener('click', (event) => {
    for (const menu of openMenus()) {
      const chosen = event.target instanceof Element && event.target.closest('.menu-panel a') !== null;
      if (!menu.contains(event.target) || chosen) {
        menu.open = false;
      }
    }
  });

  document.addEventListener('keydown', (event) => {
    if (event.key !== 'Escape') {
      return;
    }

    for (const menu of openMenus()) {
      menu.open = false;
      menu.querySelector('summary')?.focus();
    }
  });
})();

// File uploads as plain HTTP requests (see Api/Uploads.cs), so large files do not travel over the page's live
// connection. The page calls cantibeam.upload with its file input; the files go one after the other, and the page's
// component hears about progress, each finished or refused file, and the end.
window.cantibeam = window.cantibeam || {};

// Gives an element the keyboard focus after the page changed around it (an item moved or removed).
window.cantibeam.focus = (id) => document.getElementById(id)?.focus();
window.cantibeam.upload = (input, url, token, maxBytes, component) => {
  const files = Array.from(input.files || []);
  input.value = '';

  const send = (file) => new Promise((resolve) => {
    if (file.size > maxBytes) {
      resolve(component.invokeMethodAsync('Failed', file.name, 413, ''));
      return;
    }

    const request = new XMLHttpRequest();
    let reported = -1;
    request.open('POST', url + (url.includes('?') ? '&' : '?') + 'name=' + encodeURIComponent(file.name));
    request.setRequestHeader('RequestVerificationToken', token);
    request.setRequestHeader('Content-Type', file.type || 'application/octet-stream');
    request.upload.onprogress = (event) => {
      if (!event.lengthComputable) {
        return;
      }

      // Report whole percents only, so the page is not flooded with updates.
      const percent = Math.floor((event.loaded / event.total) * 100);
      if (percent !== reported) {
        reported = percent;
        component.invokeMethodAsync('Progress', file.name, percent);
      }
    };
    request.onload = () => resolve(request.status >= 200 && request.status < 300
      ? component.invokeMethodAsync('Uploaded', file.name, request.responseText)
      : component.invokeMethodAsync('Failed', file.name, request.status, request.responseText));
    request.onerror = () => resolve(component.invokeMethodAsync('Failed', file.name, 0, ''));
    request.onabort = request.onerror;
    component.invokeMethodAsync('Progress', file.name, 0);
    request.send(file);
  });

  return files.reduce((previous, file) => previous.then(() => send(file)), Promise.resolve())
    .then(() => component.invokeMethodAsync('Done'));
};

// A button with data-print prints the page (or saves it as PDF), as on a shared order of service.
document.addEventListener('click', (event) => {
  if (event.target instanceof Element && event.target.closest('[data-print]')) {
    window.print();
  }
});
