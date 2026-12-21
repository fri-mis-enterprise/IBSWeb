$(document).ready(function () {
    const spinnerWrapper = $('.loader-container');
    let isSubmitting = sessionStorage.getItem('isSubmitting') === 'true';

    // Move spinner to body if not already there
    if (!spinnerWrapper.parent().is('body')) {
        $('body').append(spinnerWrapper);
    }

    // If page was loaded during submission, show loader
    if (isSubmitting) {
        // Clear the flag immediately on the new page
        sessionStorage.removeItem('isSubmitting');
        spinnerWrapper.hide();
        $('body').removeClass('loading');
    } else {
        // Initially hide the spinner
        spinnerWrapper.hide();
    }

    // Pages restored from the back/forward cache keep the spinner that was shown on submit.
    window.addEventListener('pageshow', function (event) {
        if (event.persisted) {
            spinnerWrapper.hide();
            $('body').removeClass('loading');
        }
    });

    $('form').on('submit', function () {
        // jQuery Validate is only loaded on pages that include _ValidationScriptsPartial.
        if ($.fn.validate) {
            $(this).validate();
            if (!$(this).valid()) {
                return false; // Stop execution if invalid
            }
        }
        // Show the spinner wrapper when submitting
        spinnerWrapper.show();
        $('body').addClass('loading'); // Optional: prevent scrolling

        // Set flag for submission in progress
        sessionStorage.setItem('isSubmitting', 'true');

        // Let the form submit naturally - the spinner will show until the new page loads
        return true;
    });
});

// Blocks a second submit of a form while the first one is still loading, to prevent duplicate postings.
// Delegated to document so it runs after each page's own submit handlers and sees their preventDefault.
(function () {
    const lockedForms = new Map();

    function unlockForm(form) {
        const buttons = lockedForms.get(form);
        if (!buttons) {
            return;
        }

        buttons.forEach(function (button) {
            button.disabled = false;
        });
        delete form.dataset.submitting;
        lockedForms.delete(form);
    }

    $(document).on('submit', 'form', function (event) {
        const form = this;

        // Cancelled, invalid or AJAX-handled submits, and forms opening a new tab, never leave this page.
        if (event.isDefaultPrevented() || (form.target && form.target !== '_self')) {
            return;
        }

        if (form.dataset.submitting === 'true') {
            event.preventDefault();
            return;
        }

        form.dataset.submitting = 'true';
        lockedForms.set(form, []);

        // Disable after the browser has read the form data, so the clicked button's name/value is still sent.
        setTimeout(function () {
            const buttons = Array.from(form.elements).filter(function (element) {
                return element.type === 'submit' && !element.disabled;
            });
            buttons.forEach(function (button) {
                button.disabled = true;
            });
            lockedForms.set(form, buttons);

            // shortcut: fixed 10s unlock so same-window file downloads (page never unloads) can be resubmitted; track the download response if a slower export needs longer.
            setTimeout(function () {
                unlockForm(form);
            }, 10000);
        }, 0);
    });

    // Pages restored from the back/forward cache must not keep the locked buttons.
    window.addEventListener('pageshow', function (event) {
        if (event.persisted) {
            lockedForms.forEach(function (_, form) {
                unlockForm(form);
            });
        }
    });
})();
