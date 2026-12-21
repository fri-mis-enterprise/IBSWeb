// Only the page's Print button may print, because it records ORIGINAL vs REPRINT COPY.
// Its call to window.print() unlocks printing; Ctrl+P or the browser menu prints a notice instead.
(function () {
    const style = document.createElement('style');
    style.textContent =
        '@media print {' +
        '  html:not(.print-allowed) body > * { display: none !important; }' +
        '  html:not(.print-allowed) body::before {' +
        '    content: "Use the Print button on the page to print this document.";' +
        '    display: block; padding: 2rem; font: 16px sans-serif; text-align: center;' +
        '  }' +
        '}';
    document.head.appendChild(style);

    const nativePrint = window.print.bind(window);
    window.print = function () {
        const root = document.documentElement;
        root.classList.add('print-allowed');
        window.addEventListener('afterprint', function () {
            root.classList.remove('print-allowed');
        }, { once: true });
        nativePrint();
    };
})();
