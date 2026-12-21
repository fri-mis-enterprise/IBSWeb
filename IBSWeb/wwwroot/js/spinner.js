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