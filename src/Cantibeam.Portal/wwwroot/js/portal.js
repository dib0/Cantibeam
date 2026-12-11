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
