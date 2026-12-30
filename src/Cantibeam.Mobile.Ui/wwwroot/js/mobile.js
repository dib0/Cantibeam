// The little the app's pages need from the page itself: going to the top, and scrolling by itself while reading along.
window.cantibeamMobile = (() => {
  let timer = null;
  let rest = 0;

  // Scrolls the page down at this many pixels a second; 0 stops. It stops by itself at the end of the page.
  const scroll = (pixelsPerSecond) => {
    if (timer !== null) {
      clearInterval(timer);
      timer = null;
    }

    if (!(pixelsPerSecond > 0)) {
      return;
    }

    rest = 0;
    timer = setInterval(() => {
      rest += pixelsPerSecond / 20;
      const whole = Math.floor(rest);
      if (whole > 0) {
        rest -= whole;
        window.scrollBy(0, whole);
      }
    }, 50);
  };

  return { scroll, top: () => window.scrollTo(0, 0) };
})();
