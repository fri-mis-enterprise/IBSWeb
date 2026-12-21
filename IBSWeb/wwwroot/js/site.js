// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.
$(document).ready(function () {
    $('.js-select2').select2({
        placeholder: "Select an option...",
        allowClear: true,
        width: 'resolve',
        theme: 'classic'
    });
});

$(document).ready(function () {
    $('.js-multiple').select2({
        placeholder: "Select an option",
        allowClear: true,
        width: 'resolve',
        closeOnSelect: false
    });
});

// hack to fix jquery 3.6 focus security patch that bugs auto search in select-2
$(document).on('select2:open', (e) => {
    let searchField = document.querySelector('.select2-container--open .select2-search__field');
    if (searchField) {
        searchField.focus();
    }
});

// Non-blocking replacements for window.alert/window.confirm, styled like the rest of the app.
function showAlert(message) {
    return Swal.fire({ text: message, icon: 'warning', customClass: { htmlContainer: 'swal-preline' } });
}

function showConfirm(message) {
    return Swal.fire({
        text: message,
        icon: 'question',
        customClass: { htmlContainer: 'swal-preline' },
        showCancelButton: true,
        confirmButtonText: 'Yes',
        cancelButtonText: 'Cancel'
    }).then(function (result) {
        return result.isConfirmed;
    });
}

// Tell the user why a list failed to load and what to do about it.
function showLoadError(xhr) {
    if (xhr && xhr.statusText === 'abort') {
        return;
    }
    const status = xhr ? xhr.status : 0;
    const redirectedToLogin = !!(xhr && xhr.responseURL && xhr.responseURL.indexOf('/Identity/Account/Login') !== -1);
    if (status === 401 || redirectedToLogin) {
        Swal.fire({ text: 'Your session has expired. Please sign in again.', icon: 'info' }).then(function () {
            window.location.reload();
        });
        return;
    }
    if (status === 0) {
        showAlert("Can't reach the server. Check your connection and refresh the page.");
        return;
    }
    if (status === 403) {
        showAlert("You don't have access to this data.");
        return;
    }
    showAlert("The list couldn't be loaded. Refresh the page; if it keeps happening, contact IT.");
}

function validateDate() {
    let dateFrom = document.getElementById("dateFrom").value;
    let dateTo = document.getElementById("dateTo").value;
    if (dateFrom > dateTo) {
        showAlert("Date From must be less than or equal to Date To");
        return false;
    }
    return true;
}

function formatNumber(number) {
    return number.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
}

function formatNumberToFour(number) {
    return number.toLocaleString('en-US', { minimumFractionDigits: 4, maximumFractionDigits: 4 });
}

function roundToFour(number) {
    return Number.parseFloat((parseNumber(number)).toFixed(4)) || 0;
}

// Scales entries by ratio, rounding each line to the 4 decimals that get saved, and puts the rounding
// remainder on the last debit line so the debits equal the credits exactly.
function scaleEntriesBalanced(entries, ratio) {
    var lines = entries.map(function (entry) {
        return { entry: entry, debit: roundToFour(entry.debit * ratio), credit: roundToFour(entry.credit * ratio) };
    });
    var debitTotal = roundToFour(lines.reduce(function (sum, line) { return sum + line.debit; }, 0));
    var creditTotal = roundToFour(lines.reduce(function (sum, line) { return sum + line.credit; }, 0));
    var lastDebitLine = lines.filter(function (line) { return line.debit !== 0; }).pop();
    if (lastDebitLine) {
        lastDebitLine.debit = roundToFour(lastDebitLine.debit + creditTotal - debitTotal);
        debitTotal = creditTotal;
    }

    return { lines: lines, debitTotal: debitTotal, creditTotal: creditTotal };
}

function parseNumber(formattedNum) {
    return parseFloat(String(formattedNum).replace(/,/g, '')) || 0;
}

// Dynamic date to in books
document.addEventListener('DOMContentLoaded', function () {
    var dateFromInput = document.getElementById('DateFrom');
    var dateToInput = document.getElementById('DateTo');

    // Add an event listener to DateFrom input
    dateFromInput?.addEventListener('change', function () {
        // Set DateTo input value to DateFrom input value
        dateToInput.value = dateFromInput.value;
    });
});

// Numeric keypad on touch devices and no browser autofill history for amount, quantity and TIN fields.
// Set on first pointer/focus so rows added later by page scripts are covered too.
(function () {
    const decimalSelector = 'input[data-val-number]:not([type]), input[data-val-number][type="text"], input.moneyInput, input.money, input.editable-amount';
    const numericSelector = 'input.formattedTinNumberInput';

    function applyNumericHints(event) {
        const input = event.target;
        if (!(input instanceof HTMLInputElement) || input.inputMode) {
            return;
        }

        if (input.matches(numericSelector)) {
            input.inputMode = 'numeric';
        } else if (input.matches(decimalSelector)) {
            input.inputMode = 'decimal';
        } else {
            return;
        }

        if (!input.hasAttribute('autocomplete')) {
            input.autocomplete = 'off';
        }
    }

    document.addEventListener('pointerdown', applyNumericHints, true);
    document.addEventListener('focusin', applyNumericHints, true);
})();

// Format the tin number
document.addEventListener('DOMContentLoaded', () => {
    const inputFields = document.querySelectorAll('.formattedTinNumberInput');

    inputFields.forEach(inputField => {
        inputField.addEventListener('input', (e) => {
            let value = e.target.value.replace(/-/g, ''); // Remove existing dashes
            let formattedValue = '';

            // Add dashes after every 3 digits, keeping the last 5 digits without dashes
            for (let i = 0; i < value.length; i++) {
                if (i === 3 || i === 6 || i === 9) {
                    formattedValue += '-';
                }
                formattedValue += value[i];
            }

            // If there are more than 12 characters, don't add a dash after the 10th character (i.e., for the last 5 digits)
            if (formattedValue.length > 12) {
                formattedValue = formattedValue.substring(0, 12) + formattedValue.substring(12).replace(/-/g, '');
            }

            e.target.value = formattedValue;
        });

        inputField.addEventListener('keydown', (e) => {
            if (e.key === 'Backspace') {
                let value = e.target.value;
                // Remove the dash when backspace is pressed if it is at the end of a section of 3 digits
                if (value.endsWith('-')) {
                    e.target.value = value.slice(0, -1);
                }
            }
        });
    });
});

//navigation bar dropend implementation
document.addEventListener("DOMContentLoaded", function () {
    // Get all dropend elements
    const dropends = document.querySelectorAll(".dropend");

    // Track the currently open parent dropend
    let openParentDropend = null;

    dropends.forEach(function (dropend) {
        dropend.addEventListener("click", function (event) {
            // Stop event from bubbling up
            event.stopPropagation();

            const clickedMenu = this.querySelector(".dropdown-menu");

            // If clicking on a child menu inside an open parent, allow it
            if (openParentDropend && openParentDropend.contains(this)) {
                return;
            }

            // Close the currently open parent dropend if different
            if (openParentDropend && openParentDropend !== this) {
                const openMenu = openParentDropend.querySelector(".dropdown-menu");
                if (openMenu) {
                    openMenu.classList.remove("show");
                }
            }

            // Open the clicked dropend
            if (clickedMenu) {
                clickedMenu.classList.add("show");
                openParentDropend = this;
            }
        });
    });
});

function initializeActionDropdowns(container) {
    container
        .querySelectorAll('.actions-dropdown .dropdown-toggle')
        .forEach(toggleElement => {
            bootstrap.Dropdown.getOrCreateInstance(toggleElement, {
                popperConfig(defaultConfig) {
                    return {
                        ...defaultConfig,
                        strategy: 'fixed'
                    };
                }
            });
        });
}

$(function () {
    initializeActionDropdowns(document);
});

$(document).on('draw.dt', function (event) {
    const container = event.target.closest('.dt-container') ?? document;
    initializeActionDropdowns(container);
});

// State-changing actions require POST with an antiforgery token, so they cannot be triggered by a plain link.
function postWithToken(url) {
    const form = document.createElement('form');
    form.method = 'post';
    form.action = url;
    const token = document.createElement('input');
    token.type = 'hidden';
    token.name = '__RequestVerificationToken';
    token.value = $('input[name="__RequestVerificationToken"]').val();
    form.appendChild(token);
    document.body.appendChild(form);
    form.submit();
}
