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
    // The page may have taken the upload box away by now (a file that replaced another closes its box): then
    // there is nobody left to tell, and that is not an error.
    .then(() => component.invokeMethodAsync('Done').catch(() => {}));
};

// A button with data-print prints the page (or saves it as PDF), as on a shared order of service.
document.addEventListener('click', (event) => {
  if (event.target instanceof Element && event.target.closest('[data-print]')) {
    window.print();
  }
});

// A profile photo or an organisation's logo: the chosen picture is made small in the browser, so the portal never
// stores a large one. A profile photo is cut square (256 pixels) and sent as a JPEG; a logo keeps its shape and its
// transparency (a PNG), unless that is too heavy: then it becomes a JPEG on white. Answers null when it worked, else
// the portal's reason (or an empty text without one).
window.cantibeam.photo = async (input, url, token, size = 256, square = true) => {
  const file = input.files && input.files[0];
  input.value = '';
  if (!file) {
    return '';
  }

  try {
    const picture = await createImageBitmap(file);
    const canvas = document.createElement('canvas');
    const context = canvas.getContext('2d');
    const draw = (background) => {
      if (square) {
        const side = Math.min(picture.width, picture.height);
        canvas.width = canvas.height = size;
        if (background) {
          context.fillStyle = background;
          context.fillRect(0, 0, size, size);
        }
        context.drawImage(picture, (picture.width - side) / 2, (picture.height - side) / 2, side, side, 0, 0, size, size);
      } else {
        const scale = Math.min(1, size / Math.max(picture.width, picture.height));
        canvas.width = Math.max(1, Math.round(picture.width * scale));
        canvas.height = Math.max(1, Math.round(picture.height * scale));
        if (background) {
          context.fillStyle = background;
          context.fillRect(0, 0, canvas.width, canvas.height);
        }
        context.drawImage(picture, 0, 0, canvas.width, canvas.height);
      }
    };
    const as = (type, quality) => new Promise((resolve) => canvas.toBlob(resolve, type, quality));
    let blob = null;
    if (!square) {
      draw(null);
      blob = await as('image/png');
    }
    if (!blob || blob.size > 250 * 1024) {
      draw('#ffffff');
      blob = await as('image/jpeg', 0.85);
    }
    const answer = await fetch(url, { method: 'PUT', headers: { RequestVerificationToken: token, 'Content-Type': blob.type }, body: blob, credentials: 'same-origin' });
    if (answer.ok) {
      return null;
    }

    return (await answer.json().catch(() => ({}))).message || '';
  } catch {
    return '';
  }
};
