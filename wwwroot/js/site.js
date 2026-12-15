/**
 * Shared HTML escape utility — escapes <, >, &, ", and ' for safe insertion into HTML/attribute contexts.
 */
function escapeHtml(text) {
    if (!text) return '';
    const div = document.createElement('div');
    div.textContent = text;
    return div.innerHTML.replace(/'/g, '&#39;');
}

// Dark mode toggle with system preference support
document.addEventListener('DOMContentLoaded', function() {
  const root = document.documentElement;

  // Safe localStorage helpers (private browsing, quota exceeded, etc.)
  function getStorage(key) { try { return localStorage.getItem(key); } catch (e) { return null; } }
  function setStorage(key, val) { try { localStorage.setItem(key, val); } catch (e) { /* unavailable */ } }

  const saved = getStorage('theme');

  // Apply saved theme or detect system preference
  if (saved) {
    root.setAttribute('data-theme', saved);
  } else {
    // Detect system preference
    const prefersDark = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
    const systemTheme = prefersDark ? 'dark' : 'light';
    root.setAttribute('data-theme', systemTheme);
  }

  // Listen for system theme changes
  if (window.matchMedia) {
    window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', function(e) {
      // Only auto-switch if user hasn't manually set a preference
      if (!getStorage('theme')) {
        const newTheme = e.matches ? 'dark' : 'light';
        root.setAttribute('data-theme', newTheme);
      }
    });
  }

  // Set up toggle button
  const btn = document.getElementById('themeToggle');
  if (btn) {
    btn.addEventListener('click', function(e) {
      e.preventDefault();
      const current = root.getAttribute('data-theme');
      const newTheme = current === 'dark' ? 'light' : 'dark';
      root.setAttribute('data-theme', newTheme);
      setStorage('theme', newTheme);
      Logger.log('Site', 'Theme switched to:', newTheme);
    });
  }

  // Sidebar User Menu
  const userMenuTrigger = document.getElementById('sidebarUserMenuTrigger');
  const userMenu = document.getElementById('sidebarUserMenu');

  if (userMenuTrigger && userMenu) {
    const toggleUserMenu = (show) => {
      const isOpen = show !== undefined ? show : !userMenu.classList.contains('is-open');
      userMenu.classList.toggle('is-open', isOpen);
      userMenuTrigger.setAttribute('aria-expanded', String(isOpen));
    };

    // Toggle on click
    userMenuTrigger.addEventListener('click', (e) => {
      e.stopPropagation();
      toggleUserMenu();
    });

    // Toggle on Enter/Space
    userMenuTrigger.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        toggleUserMenu();
      } else if (e.key === 'Escape') {
        toggleUserMenu(false);
      }
    });

    // Close when clicking outside
    document.addEventListener('click', (e) => {
      if (!userMenuTrigger.contains(e.target) && !userMenu.contains(e.target)) {
        toggleUserMenu(false);
      }
    });

    // Close on Escape from within menu
    userMenu.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') {
        toggleUserMenu(false);
        userMenuTrigger.focus();
      }
    });

    // Keyboard navigation within menu
    userMenu.addEventListener('keydown', (e) => {
      const items = userMenu.querySelectorAll('.sidebar-user-menu__item');
      const currentIndex = Array.from(items).indexOf(document.activeElement);

      if (e.key === 'ArrowDown') {
        e.preventDefault();
        const nextIndex = currentIndex < items.length - 1 ? currentIndex + 1 : 0;
        items[nextIndex].focus();
      } else if (e.key === 'ArrowUp') {
        e.preventDefault();
        const prevIndex = currentIndex > 0 ? currentIndex - 1 : items.length - 1;
        items[prevIndex].focus();
      }
    });

  }

  // Easter egg: Shift Swap game (Ctrl+Click on .brand)
  // Using event delegation to catch clicks anywhere within .brand
  document.addEventListener('click', async function(e) {
    // Check if the click (or any parent of the clicked element) is within .brand
    const brandElement = e.target.closest('.brand, .sidebar-brand, .page-loader__brand');

    // If not clicking within .brand area, ignore
    if (!brandElement) return;

    // Brand area clicked

    // Shift+Click (no Ctrl/Cmd) opens the hidden Appearance picker.
    // Thematic pun: the *Shift* key opens appearance in *Shift*Manager.
    if (e.shiftKey && !e.ctrlKey && !e.metaKey) {
      e.preventDefault();
      e.stopPropagation();

      // Lazy-load picker assets on first open.
      if (!window.ThemePicker) {
        if (!document.querySelector('link[href*="theme-picker.css"]')) {
          const cssLink = document.createElement('link');
          cssLink.rel = 'stylesheet';
          cssLink.href = '/css/theme-picker.css?v=' + Date.now();
          document.head.appendChild(cssLink);
        }
        if (!document.querySelector('script[src*="theme-picker.js"]')) {
          const script = document.createElement('script');
          script.src = '/js/theme-picker.js?v=' + Date.now();
          script.onload = function () { if (window.ThemePicker) window.ThemePicker.open(); };
          document.head.appendChild(script);
          return;
        }
      }
      if (window.ThemePicker) window.ThemePicker.open();
      return;
    }

    // Only trigger game if Ctrl/Cmd key is pressed
    if (e.ctrlKey || e.metaKey) {
      e.preventDefault();
      e.stopPropagation();

      // Dynamically load game assets if not already loaded
      if (!window.ShiftSwapGame) {

        // Load CSS
        if (!document.querySelector('link[href*="shift-swap-game.css"]')) {
          const cssLink = document.createElement('link');
          cssLink.rel = 'stylesheet';
          cssLink.href = '/css/shift-swap-game.css?v=' + Date.now();
          document.head.appendChild(cssLink);
        }

        // Load JavaScript (only if not already loaded)
        if (!document.querySelector('script[src*="shift-swap-game.js"]')) {
          const script = document.createElement('script');
          script.src = '/js/shift-swap-game.js?v=' + Date.now();
          document.head.appendChild(script);

          // Wait for script to load
          await new Promise((resolve) => {
            script.onload = resolve;
            script.onerror = () => {
              Logger.error('Site', 'Failed to load Shift Swap game script');
              resolve();
            };
          });
        }
      }

      // Open the Shift Swap game
      if (window.ShiftSwapGame) {
        window.ShiftSwapGame.open();
      } else {
        Logger.error('Site', 'ShiftSwapGame not loaded!');
      }
    }
    // Normal clicks work as usual (no special handling needed)
  });

  // Easter egg handler ready

});

// Enhanced staffing adjustments with better UX
async function adjustStaffing(url, payload, onOk, onError, evt) {
  const button = (evt || window.event)?.target;
  const originalText = button?.textContent;

  // Add loading state
  if (button) {
    button.disabled = true;
    button.style.opacity = '0.6';
    button.textContent = '⋯';
  }

  try {
    const csrfToken = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
    const fetchHeaders = {
      'Content-Type': 'application/json',
      'X-Requested-With': 'XMLHttpRequest'
    };
    if (csrfToken) fetchHeaders['RequestVerificationToken'] = csrfToken;

    const res = await fetch(url, {
      method: 'POST',
      headers: fetchHeaders,
      credentials: 'same-origin',
      body: JSON.stringify(payload)
    });

    // Try to parse as JSON, fallback to text if it fails
    let data;
    const contentType = res.headers.get('content-type');
    const rawText = await res.text();
    try {
      data = contentType && contentType.includes('application/json')
        ? JSON.parse(rawText)
        : { message: rawText };
    } catch (parseError) {
      Logger.warn('Site', 'Failed to parse response, using text:', parseError);
      data = { message: rawText };
    }

    if (res.ok) {
      // Success animation
      if (button) {
        button.style.background = '#2e7d32';
        button.style.color = 'white';
        setTimeout(() => {
          button.style.background = '';
          button.style.color = '';
        }, 300);
      }

      onOk(data);
    } else {
      // Error animation
      if (button) {
        button.style.background = '#dc3545';
        button.style.color = 'white';
        setTimeout(() => {
          button.style.background = '';
          button.style.color = '';
        }, 300);
      }

      // Show toast notification instead of alert
      showToast(data.message || (window.AppLocalizer?.Error_OperationFailed || 'Operation failed'), 'error');
      onError && onError(data);
    }
  } catch (e) {
    Logger.error('Site', e);
    if (button) {
      button.style.background = '#dc3545';
      button.style.color = 'white';
      setTimeout(() => {
        button.style.background = '';
        button.style.color = '';
      }, 300);
    }
    showToast(window.AppLocalizer?.Error_NetworkError || 'Network error - please try again', 'error');
  } finally {
    // Reset button state
    if (button) {
      button.disabled = false;
      button.style.opacity = '';
      button.textContent = originalText;
    }
  }
}

// Toast notification system (B-052: Delegate to standardized Toast API)
// This function is kept for backward compatibility with existing code
// The actual implementation is in toast-notifications.js which provides:
// - Queue management (max 1 visible at a time)
// - 5 second auto-dismiss
// - Consistent styling via CSS components
// - RTL support
// - Screen reader announcements
function showToast(message, type = 'info') {
  // Delegate to the new Toast API if available
  if (window.Toast) {
    const typeMap = {
      'success': 'success',
      'info': 'info',
      'warning': 'warning',
      'error': 'error',
      'danger': 'error'
    };
    const mappedType = typeMap[type] || 'success';
    window.Toast.show(message, mappedType);
    return;
  }

  // Fallback for edge cases where Toast API isn't loaded yet
  Logger.warn('Site', 'Toast API not available, using fallback');
  const toast = document.createElement('div');
  toast.className = `toast toast-${type}`;
  toast.textContent = message;

  const reducedMotion = window.ReducedMotion && window.ReducedMotion.isEnabled();

  toast.style.cssText = `
    position: fixed;
    top: 20px;
    right: 20px;
    padding: 12px 20px;
    border-radius: 6px;
    color: white;
    font-weight: 500;
    z-index: 1000;
    transform: translateX(${reducedMotion ? '0' : '400px'});
    transition: ${reducedMotion ? 'none' : 'transform 0.3s ease'};
    max-width: 300px;
    word-wrap: break-word;
    ${type === 'error' ? 'background: #dc3545;' : 'background: #2e7d32;'}
  `;

  document.body.appendChild(toast);

  if (!reducedMotion) {
    setTimeout(() => {
      toast.style.transform = 'translateX(0)';
    }, 10);
  }

  const displayTime = 5000; // B-052: 5 seconds
  const animationTime = reducedMotion ? 0 : 300;

  setTimeout(() => {
    if (!reducedMotion) {
      toast.style.transform = 'translateX(400px)';
    }
    setTimeout(() => {
      if (document.body.contains(toast)) {
        document.body.removeChild(toast);
      }
    }, animationTime);
  }, displayTime);
}

// Add keyboard shortcuts for the v1 calendar pages (Month / Week / Day / Table).
// IMPORTANT: the v2 "Excel" calendars (Shifts / Chores / OnCall / Overview) ship their own
// cell-level keyboard navigation in calendar-keyboard-nav.js. Both listeners live on `document`,
// so without this guard a plain ArrowLeft/Right here would ALSO fire on a v2 page and click a
// stray `a[href*="Calendar/Month"]` link — yanking the user off the grid (observed as an
// unexpected page refresh / redirect to the week view, or Chores -> Shifts). Bail out whenever a
// v2 excel-calendar is present so this handler only governs the v1 pages it was written for.
document.addEventListener('keydown', (e) => {
  if (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA') return;
  if (document.querySelector('.excel-calendar')) return; // v2 page owns its keyboard nav

  if (e.key === 'ArrowLeft' || e.key === 'h') {
    const prevButton = document.querySelector('a[href*="Calendar/Month"]:first-child');
    if (prevButton) prevButton.click();
  } else if (e.key === 'ArrowRight' || e.key === 'l') {
    const nextButton = document.querySelector('a[href*="Calendar/Month"]:nth-child(3)');
    if (nextButton) nextButton.click();
  } else if (e.key === 't' || e.key === 'Home') {
    const todayButton = document.querySelector('a[href="/Calendar/Month"]');
    if (todayButton) todayButton.click();
  }
});

// Advanced tooltip portal system
let tooltipPortal = null;

document.addEventListener('DOMContentLoaded', () => {
  // Create tooltip portal container
  tooltipPortal = document.createElement('div');
  tooltipPortal.id = 'tooltip-portal';
  tooltipPortal.style.cssText = `
    position: fixed;
    top: 0;
    left: 0;
    width: 100vw;
    height: 100vh;
    pointer-events: none;
    z-index: 2147483647;
  `;
  document.body.appendChild(tooltipPortal);

  document.addEventListener('mouseenter', (e) => {
    // Ensure e.target is an Element before calling closest()
    if (!(e.target instanceof Element)) return;

    const tooltip = e.target.closest('.assignment-tooltip');
    if (!tooltip) return;

    const tooltipContent = tooltip.querySelector('.tooltip-content');
    if (!tooltipContent) return;

    // Clone tooltip content and move to portal
    const clonedTooltip = tooltipContent.cloneNode(true);
    clonedTooltip.style.cssText = `
      position: fixed !important;
      z-index: 2147483647 !important;
      background: rgba(0, 0, 0, 0.9) !important;
      color: white !important;
      border: 2px solid white !important;
      padding: 1rem !important;
      border-radius: 8px !important;
      min-width: 280px !important;
      max-width: 450px !important;
      font-size: 14px !important;
      line-height: 1.4 !important;
      display: block !important;
      visibility: visible !important;
      opacity: 1 !important;
      transform: none !important;
      pointer-events: none !important;
    `;

    tooltipPortal.appendChild(clonedTooltip);

    // Position tooltip near mouse cursor
    const handleMouseMove = (moveEvent) => {
      const x = moveEvent.clientX;
      const y = moveEvent.clientY;
      const rect = clonedTooltip.getBoundingClientRect();
      const viewportWidth = window.innerWidth;
      const viewportHeight = window.innerHeight;

      let left = x + 15;
      let top = y + 15;

      // Adjust if tooltip would go off right edge
      if (left + rect.width > viewportWidth - 20) {
        left = x - rect.width - 15;
      }

      // Adjust if tooltip would go off bottom edge
      if (top + rect.height > viewportHeight - 20) {
        top = y - rect.height - 15;
      }

      // Adjust if tooltip would go off left edge
      if (left < 10) {
        left = 10;
      }

      // Adjust if tooltip would go off top edge
      if (top < 10) {
        top = 10;
      }

      clonedTooltip.style.left = left + 'px';
      clonedTooltip.style.top = top + 'px';
    };

    // Initial positioning
    handleMouseMove(e);

    tooltip.addEventListener('mousemove', handleMouseMove);
    tooltip.addEventListener('mouseleave', () => {
      tooltip.removeEventListener('mousemove', handleMouseMove);
      if (clonedTooltip.parentNode) {
        clonedTooltip.parentNode.removeChild(clonedTooltip);
      }
    }, { once: true });
  }, true);
});


// Modern Shift Creation System
let currentModalData = null;

function openShiftModal(date) {
  const availableTypes = window.shiftTypes || [];
  currentModalData = { date, availableTypes };

  const modal = document.getElementById('shiftModal');
  if (!modal) {
    createShiftModal();
  }

  // Reset modal state
  resetShiftModal();

  // Populate shift types
  populateShiftTypes(availableTypes);

  // Set date in modal
  document.getElementById('modalDate').textContent = new Date(date).toLocaleDateString('en-US', {
    weekday: 'long',
    year: 'numeric',
    month: 'long',
    day: 'numeric'
  });

  // Show modal
  document.getElementById('shiftModal').classList.add('show');
  document.body.style.overflow = 'hidden';
}

function createShiftModal() {
  const companies = window.companies || [];
  const showCompanySelector = companies.length > 1;

  const companySelectorHTML = showCompanySelector ? `
    <div class="form-group">
      <label class="form-label">${window.AppLocalizer.Company}</label>
      <select id="companySelect" class="form-input" onchange="filterShiftTypesByCompany()">
        ${companies.map(c => `<option value="${c.id}">${c.name}</option>`).join('')}
      </select>
    </div>
  ` : '';

  const modalHTML = `
    <div id="shiftModal" class="shift-creation-modal">
      <div class="modal-content">
        <div class="modal-header">
          <h2 class="modal-title">${window.AppLocalizer.CreateNewShift}</h2>
          <button class="modal-close" onclick="closeShiftModal()">×</button>
        </div>

        <div class="form-group">
          <label class="form-label">${window.AppLocalizer.Date}</label>
          <div id="modalDate" style="padding: .75rem 1rem; background: var(--surface); border-radius: .75rem; color: var(--text); font-weight: 500;"></div>
        </div>

        ${companySelectorHTML}

        <div class="form-group">
          <label class="form-label">${window.AppLocalizer.ShiftNameOptional}</label>
          <input type="text" id="shiftName" class="form-input" placeholder="${window.AppLocalizer.ShiftNamePlaceholder}">
        </div>

        <div class="form-group">
          <label class="form-label">${window.AppLocalizer.ShiftType}</label>
          <div id="shiftTypeGrid" class="shift-type-grid"></div>
        </div>

        <div class="form-group">
          <label class="form-label">${window.AppLocalizer.RequiredStaff}</label>
          <div class="staffing-controls">
            <span class="staffing-label">${window.AppLocalizer.NumberOfPeopleNeeded}</span>
            <div class="staffing-buttons">
              <button type="button" class="staffing-btn" onclick="adjustStaffingCount(-1)">−</button>
              <div id="staffingCount" class="staffing-count">1</div>
              <button type="button" class="staffing-btn" onclick="adjustStaffingCount(1)">+</button>
            </div>
          </div>
        </div>

        <div class="modal-actions">
          <button type="button" class="btn-modal secondary" onclick="closeShiftModal()">${window.AppLocalizer.Cancel}</button>
          <button type="button" class="btn-modal primary" onclick="createShift()">${window.AppLocalizer.CreateShift}</button>
        </div>
      </div>
    </div>
  `;

  document.body.insertAdjacentHTML('beforeend', modalHTML);

  // Close modal when clicking outside
  document.getElementById('shiftModal').addEventListener('click', (e) => {
    if (e.target.id === 'shiftModal') {
      closeShiftModal();
    }
  });

  // Close modal with Escape key
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && document.getElementById('shiftModal').classList.contains('show')) {
      closeShiftModal();
    }
  });
}

function resetShiftModal() {
  document.getElementById('shiftName').value = '';
  document.getElementById('staffingCount').textContent = '1';
  document.querySelectorAll('.shift-type-option').forEach(option => {
    option.classList.remove('selected');
  });
}

function populateShiftTypes(types) {
  const grid = document.getElementById('shiftTypeGrid');
  grid.innerHTML = '';

  // Get selected company if selector exists
  const companySelect = document.getElementById('companySelect');
  const selectedCompanyId = companySelect ? parseInt(companySelect.value) : null;

  // Filter types by selected company
  const filteredTypes = selectedCompanyId
    ? types.filter(t => t.companyId === selectedCompanyId)
    : types;

  if (filteredTypes.length === 0) {
    grid.innerHTML = `<div style="color: var(--muted); text-align: center; padding: 2rem;">${window.AppLocalizer.NoShiftTypesAvailable}</div>`;
    return;
  }

  filteredTypes.forEach((type, index) => {
    const option = document.createElement('div');
    option.className = 'shift-type-option';
    option.dataset.typeId = type.id;
    option.dataset.typeKey = type.key;
    option.onclick = () => selectShiftType(option);
    // B-037: Make shift type options keyboard navigable
    option.setAttribute('tabindex', '0');
    option.setAttribute('role', 'option');
    option.setAttribute('aria-selected', 'false');

    // B-037: Handle keyboard selection
    option.onkeydown = (e) => {
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        selectShiftType(option);
      } else if (e.key === 'ArrowRight' || e.key === 'ArrowDown') {
        e.preventDefault();
        const next = option.nextElementSibling;
        if (next && next.classList.contains('shift-type-option')) {
          next.focus();
        }
      } else if (e.key === 'ArrowLeft' || e.key === 'ArrowUp') {
        e.preventDefault();
        const prev = option.previousElementSibling;
        if (prev && prev.classList.contains('shift-type-option')) {
          prev.focus();
        }
      }
    };

    const companyLabel = type.companyName && selectedCompanyId === null
      ? `<div class="shift-type-company">${type.companyName}</div>`
      : '';

    option.innerHTML = `
      <div class="shift-type-name">${type.name}</div>
      <div class="shift-type-time">${type.start} - ${type.end}</div>
      ${companyLabel}
    `;

    grid.appendChild(option);
  });

  // B-037: Set up listbox role on grid
  grid.setAttribute('role', 'listbox');
  grid.setAttribute('aria-label', window.AppLocalizer?.ShiftType || 'Shift Type');
}

function filterShiftTypesByCompany() {
  if (!currentModalData) return;
  populateShiftTypes(currentModalData.availableTypes);
}

function selectShiftType(option) {
  // Remove selection from all options
  document.querySelectorAll('.shift-type-option').forEach(opt => {
    opt.classList.remove('selected');
    opt.setAttribute('aria-selected', 'false'); // B-037
  });

  // Select clicked option
  option.classList.add('selected');
  option.setAttribute('aria-selected', 'true'); // B-037
}

function adjustStaffingCount(delta) {
  const countElement = document.getElementById('staffingCount');
  let current = parseInt(countElement.textContent);
  current = Math.max(1, current + delta);
  countElement.textContent = current;
}

function closeShiftModal() {
  document.getElementById('shiftModal').classList.remove('show');
  document.body.style.overflow = '';
}

async function createShift() {
  const shiftName = document.getElementById('shiftName').value.trim();
  const staffingCount = parseInt(document.getElementById('staffingCount').textContent);
  const selectedType = document.querySelector('.shift-type-option.selected');

  if (!selectedType) {
    showToast(window.AppLocalizer.PleaseSelectShiftType, 'error');
    return;
  }

  if (!currentModalData) {
    showToast(window.AppLocalizer.InvalidDateData, 'error');
    return;
  }

  // Get companyId from selected shift type
  const selectedTypeId = parseInt(selectedType.dataset.typeId);
  const shiftType = currentModalData.availableTypes.find(t => t.id === selectedTypeId);

  const payload = {
    date: currentModalData.date,
    shiftTypeId: selectedTypeId,
    delta: staffingCount,
    concurrency: 0,
    companyId: shiftType ? shiftType.companyId : null
  };

  try {
    // First create the shift instance with required staffing
    const adjustUrl = window.location.pathname.includes('Month') ? '/Calendar/Month?handler=Adjust' :
                     window.location.pathname.includes('Week') ? '/Calendar/Week?handler=Adjust' :
                     '/Calendar/Day?handler=Adjust';

    const csrfToken2 = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
    const createHeaders = {
      'Content-Type': 'application/json',
      'X-Requested-With': 'XMLHttpRequest'
    };
    if (csrfToken2) createHeaders['RequestVerificationToken'] = csrfToken2;

    const res = await fetch(adjustUrl, {
      method: 'POST',
      headers: createHeaders,
      credentials: 'same-origin',
      body: JSON.stringify(payload)
    });

    // Try to parse as JSON, fallback to text if it fails
    let data;
    const contentType = res.headers.get('content-type');
    const rawText = await res.text();
    try {
      data = contentType && contentType.includes('application/json')
        ? JSON.parse(rawText)
        : { message: rawText };
    } catch (parseError) {
      Logger.warn('Site', 'Failed to parse response, using text:', parseError);
      data = { message: rawText };
    }

    if (!res.ok) {
      throw new Error(data.message || window.AppLocalizer.FailedToCreateShift);
    }

    // If shift name is provided, update it through assignment
    if (shiftName) {
      // Store the shift name to be used when first user is assigned
      localStorage.setItem(`pendingShiftName_${currentModalData.date}_${selectedType.dataset.typeId}`, shiftName);
    }

    const personText = staffingCount === 1 ? window.AppLocalizer.Person : window.AppLocalizer.People;
    showToast(`${window.AppLocalizer.ShiftCreatedSuccessfully} ${staffingCount} ${personText} ${window.AppLocalizer.Required}.`, 'success');
    closeShiftModal();

    // Reload the page to show the new shift
    window.location.reload();

  } catch (error) {
    Logger.error('Site', 'Error creating shift:', error);
    showToast(error.message || window.AppLocalizer.FailedToCreateShift, 'error');
  }
}

// B-052: Removed duplicate showToast function - using standardized Toast API from toast-notifications.js

window.adjustStaffing = adjustStaffing;
window.openShiftModal = openShiftModal;

// Access Denied Popup System
document.addEventListener('DOMContentLoaded', function() {
  // Check for access denied parameter
  const urlParams = new URLSearchParams(window.location.search);
  if (urlParams.get('accessDenied') === 'true') {
    showAccessDeniedPopup();

    // Remove the parameter from URL without refreshing
    const url = new URL(window.location);
    url.searchParams.delete('accessDenied');
    window.history.replaceState({}, document.title, url.toString());
  }
});

function showAccessDeniedPopup() {
  // Check for reduced motion preference (B-001-EXT)
  const reducedMotion = window.ReducedMotion && window.ReducedMotion.isEnabled();

  // Create popup overlay
  const overlay = document.createElement('div');
  overlay.style.cssText = `
    position: fixed;
    top: 0;
    left: 0;
    width: 100vw;
    height: 100vh;
    background: rgba(0, 0, 0, 0.5);
    z-index: 10000;
    display: flex;
    align-items: center;
    justify-content: center;
    ${reducedMotion ? '' : 'animation: fadeIn 0.3s ease;'}
  `;

  // Create popup content
  const popup = document.createElement('div');
  popup.style.cssText = `
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 1rem;
    padding: 2rem;
    max-width: 400px;
    text-align: center;
    box-shadow: 0 8px 32px rgba(0, 0, 0, 0.2);
    ${reducedMotion ? '' : 'animation: slideIn 0.3s ease;'}
  `;

  popup.innerHTML = `
    <div style="color: var(--danger); font-size: 3rem; margin-bottom: 1rem;">🚫</div>
    <h3 style="color: var(--text); margin: 0 0 1rem 0; font-size: 1.5rem;">${window.AppLocalizer.AccessDenied}</h3>
    <p style="color: var(--muted); margin: 0 0 2rem 0; line-height: 1.5;">
      ${window.AppLocalizer.AccessDeniedMessage}
    </p>
    <button id="closeAccessDenied" style="
      background: var(--primary);
      color: white;
      border: none;
      padding: 0.75rem 2rem;
      border-radius: 0.5rem;
      font-weight: 600;
      cursor: pointer;
      transition: all 0.3s ease;
    ">${window.AppLocalizer.Understood}</button>
  `;

  overlay.appendChild(popup);
  document.body.appendChild(overlay);

  // Add CSS animations
  const style = document.createElement('style');
  style.textContent = `
    @keyframes fadeIn {
      from { opacity: 0; }
      to { opacity: 1; }
    }
    @keyframes slideIn {
      from { transform: translateY(-20px) scale(0.95); opacity: 0; }
      to { transform: translateY(0) scale(1); opacity: 1; }
    }
  `;
  document.head.appendChild(style);

  // Close popup handlers (B-001-EXT: Respects prefers-reduced-motion)
  function closePopup() {
    const reducedMotion = window.ReducedMotion && window.ReducedMotion.isEnabled();
    const animationTime = reducedMotion ? 0 : 300;

    if (!reducedMotion) {
      overlay.style.animation = 'fadeIn 0.3s ease reverse';
      popup.style.animation = 'slideIn 0.3s ease reverse';
    }
    setTimeout(() => {
      if (document.body.contains(overlay)) {
        document.body.removeChild(overlay);
      }
      if (document.head.contains(style)) {
        document.head.removeChild(style);
      }
    }, animationTime);
  }

  document.getElementById('closeAccessDenied').addEventListener('click', closePopup);
  overlay.addEventListener('click', function(e) {
    if (e.target === overlay) {
      closePopup();
    }
  });

  // Close with Escape key
  function handleEscape(e) {
    if (e.key === 'Escape') {
      closePopup();
      document.removeEventListener('keydown', handleEscape);
    }
  }
  document.addEventListener('keydown', handleEscape);

  // Auto-close after 5 seconds
  setTimeout(closePopup, 5000);
}

// ============= SHIFT INSTANCE DELETION =============

/**
 * Delete a shift instance and all its assignments
 * @param {string} pageUrl - The page URL (e.g., '/Calendar/Month', '/Calendar/Week', '/Calendar/Day')
 * @param {number} instanceId - The shift instance ID to delete
 * @param {Event} event - The click event
 */
async function confirmDeleteShiftInstance(pageUrl, instanceId, event) {
    event.stopPropagation();

    if (!confirm(window.AppLocalizer.ConfirmDeleteShift)) {
        return;
    }

    try {
        const delCsrfToken = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
        const delHeaders = {
            'Content-Type': 'application/json',
            'X-Requested-With': 'XMLHttpRequest'
        };
        if (delCsrfToken) delHeaders['RequestVerificationToken'] = delCsrfToken;

        const response = await fetch(`${pageUrl}?handler=DeleteShiftInstance`, {
            method: 'POST',
            headers: delHeaders,
            credentials: 'same-origin',
            body: JSON.stringify({
                shiftInstanceId: instanceId
            })
        });

        if (!response.ok) {
            window.FeedbackModal.show('error', window.AppLocalizer?.Error_FailedToDeleteShift || 'Failed to delete shift. Please try again.');
            return;
        }

        const result = await response.json();

        if (result.success) {
            // Reload page to show updated state
            location.reload();
        } else {
            window.FeedbackModal.show('error', (window.AppLocalizer?.Error_Prefix || 'Error: ') + result.error);
        }
    } catch (error) {
        Logger.error('Site', 'Error deleting shift instance:', error);
        window.FeedbackModal.show('error', window.AppLocalizer?.Error_FailedToDeleteShift || 'Failed to delete shift. Please try again.');
    }
}

// ============= COMMAND PALETTE =============

// PT-21 (R167, Q2): the palette lists what the sidebar lists. _Layout.cshtml (partial _NavPaletteData) writes the signed-in
// user's visible navigation leaves - grants, feature flags and the Owner's sidebar rules already applied on the server - into
// <script type="application/json" id="navPaletteData">. With that block the palette is exactly that list; a page without the
// block keeps the old hard-coded list below. A block that cannot be read gives an EMPTY palette, never the old list (the old
// list knows nothing about the rules). This function is DOM-free (Node tests: tests/js/command-palette-source.test.js).
function navPalettePagesFromJson(text) {
  let data;
  try {
    data = JSON.parse(text);
  } catch (e) {
    return [];
  }
  if (!Array.isArray(data)) return [];
  const pages = [];
  data.forEach(function(entry) {
    if (!entry || typeof entry !== 'object') return;
    const title = entry.title;
    const route = entry.route;
    if (typeof title !== 'string' || title === '') return;
    // Only a plain same-site path: one leading slash, no backslash, no control character (no javascript:, //host or /\host).
    if (typeof route !== 'string' || !/^\/(?![\/\\])[^\\\u0000-\u001f]*$/.test(route)) return;
    pages.push({
      key: typeof entry.key === 'string' ? entry.key : '',
      title: title,
      subtitle: '',
      url: route,
      icon: (typeof entry.icon === 'string' && entry.icon !== '') ? entry.icon : 'file-text'
    });
  });
  return pages;
}

function getCommandPalettePages() {
  const block = document.getElementById('navPaletteData');
  if (block) return navPalettePagesFromJson(block.textContent);
  return getLegacyCommandPalettePages();
}

// The old hard-coded list: only the fallback for a page that does not carry the navPaletteData block.
// Note: Command palette pages will use localized strings from window.AppLocalizer
function getLegacyCommandPalettePages() {
  return [
    // Manager/Admin Pages
    { title: window.AppLocalizer.Home, subtitle: window.AppLocalizer.DashboardOverview, url: '/Home/Index', icon: 'home', roles: ['Manager', 'Director', 'Owner'] },
    { title: `${window.AppLocalizer.Calendar} - ${window.AppLocalizer?.Nav_MonthView || 'Month View'}`, subtitle: window.AppLocalizer.MonthlySchedule, url: '/Calendar/Month', icon: 'calendar', roles: ['all'] },
    { title: `${window.AppLocalizer.Calendar} - ${window.AppLocalizer?.Nav_WeekView || 'Week View'}`, subtitle: window.AppLocalizer.WeeklySchedule, url: '/Calendar/Week', icon: '📆', roles: ['all'] },
    { title: `${window.AppLocalizer.Calendar} - ${window.AppLocalizer?.Nav_DayView || 'Day View'}`, subtitle: window.AppLocalizer.DailySchedule, url: '/Calendar/Day', icon: 'file-text', roles: ['all'] },
    { title: window.AppLocalizer?.Nav_Requests || 'Requests', subtitle: window.AppLocalizer.ManageRequests, url: '/Requests/Index', icon: 'pencil', roles: ['Manager', 'Director', 'Owner'] },
    { title: window.AppLocalizer?.Nav_Analytics || 'Analytics', subtitle: window.AppLocalizer.ViewReports, url: '/Admin/Analytics', icon: 'bar-chart-2', roles: ['Manager', 'Director', 'Owner'] },
    { title: window.AppLocalizer?.Nav_Users || 'Users', subtitle: window.AppLocalizer.ManageEmployees, url: '/Admin/Users', icon: 'users', roles: ['Manager', 'Director', 'Owner'] },
    { title: window.AppLocalizer?.Nav_Companies || 'Companies', subtitle: window.AppLocalizer.ManageOrganizations, url: '/Admin/Companies', icon: 'users', roles: ['Owner'] },
    { title: window.AppLocalizer?.Nav_Directors || 'Directors', subtitle: window.AppLocalizer.AssignDirectors, url: '/Admin/Directors', icon: '👔', roles: ['Owner'] },
    { title: window.AppLocalizer?.Nav_Configuration || 'Configuration', subtitle: window.AppLocalizer.SystemSettings, url: '/Admin/Config', icon: 'settings', roles: ['Manager', 'Director', 'Owner'] },
    { title: window.AppLocalizer?.Nav_ShiftTypes || 'Shift Types', subtitle: window.AppLocalizer.ManageShiftDefinitions, url: '/Admin/ShiftTypes', icon: 'clock', roles: ['Manager', 'Director', 'Owner'] },
    { title: window.AppLocalizer?.Nav_TimeOff || 'Time Off', subtitle: window.AppLocalizer.ApprovedTimeOff, url: '/Admin/TimeOff', icon: 'clock', roles: ['Manager', 'Director', 'Owner'] },
    { title: window.AppLocalizer?.Nav_AuditLog || 'Audit Log', subtitle: window.AppLocalizer.SystemActivityLog, url: '/Admin/AuditLog', icon: 'file-text', roles: ['Owner'] },
    { title: window.AppLocalizer?.Nav_Chores || 'Chores', subtitle: window.AppLocalizer.TaskManagement, url: '/Public/Chores', icon: '🗂️', roles: ['all'] },
    { title: window.AppLocalizer?.Nav_OnDuty || 'On Duty', subtitle: window.AppLocalizer.CurrentDutyRoster, url: '/Public/OnDuty', icon: 'check-circle', roles: ['all'] },

    // Ops Console Scheduler (NEW)
    { title: window.AppLocalizer?.Nav_ScheduleTable || 'Schedule Table', subtitle: window.AppLocalizer?.Nav_ScheduleTableDesc || 'Operations console for shift assignments', url: '/Calendar/Table', icon: 'bar-chart-2', roles: ['Manager', 'Director', 'Owner'] },
    { title: window.AppLocalizer?.Nav_Blueprints || 'Blueprints', subtitle: window.AppLocalizer?.Nav_BlueprintsDesc || 'Manage shift types with localized names', url: '/Owner/Blueprints', icon: '📐', roles: ['Owner'] },
    { title: window.AppLocalizer?.Nav_Programs || 'Programs', subtitle: window.AppLocalizer?.Nav_ProgramsDesc || 'Create weekly shift templates and generate instances', url: '/Owner/Programs', icon: 'file-text', roles: ['Owner'] },
    { title: window.AppLocalizer?.Nav_MasterPrograms || 'Master Programs', subtitle: window.AppLocalizer?.Nav_MasterProgramsDesc || 'Compose full weekly schedules from multiple programs', url: '/Owner/MasterPrograms', icon: '🗂️', roles: ['Owner'] },
    { title: window.AppLocalizer?.Nav_RoleTemplates || 'Role Templates', subtitle: window.AppLocalizer?.Nav_RoleTemplatesDesc || 'Manage system and custom role templates', url: '/Owner/Hub/RoleTemplates', icon: 'user', roles: ['Owner'] },

    // Employee Pages
    { title: window.AppLocalizer?.Nav_MyRequests || 'My Requests', subtitle: window.AppLocalizer.ViewMyRequests, url: '/My/Requests', icon: 'pencil', roles: ['Employee', 'Trainee'] },
    { title: window.AppLocalizer?.Nav_MyGroups || 'My Groups', subtitle: window.AppLocalizer?.ViewGroupMembers || 'View group members', url: '/MyTeam/Index', icon: 'users', roles: ['Employee', 'Trainee'] },
    { title: window.AppLocalizer?.Nav_CompanyOverview || 'Company Overview', subtitle: window.AppLocalizer?.OverviewCalendarDesc || 'Company-wide view of all assignments', url: '/Calendar/Overview', icon: 'file-text', roles: ['all'] },
    { title: window.AppLocalizer?.Nav_MyProfile || 'My Profile', subtitle: window.AppLocalizer.UpdateMyInformation, url: '/My/Profile', icon: 'user', roles: ['Employee', 'Trainee'] },
    { title: window.AppLocalizer?.Nav_Notifications || 'Notifications', subtitle: window.AppLocalizer.ViewNotifications, url: '/My/NotificationCenter', icon: 'bell', roles: ['all'] }
  ];
}

let commandPaletteState = {
  isOpen: false,
  selectedIndex: -1,
  filteredPages: [],
  recentPages: []
};

// Initialize command palette
document.addEventListener('DOMContentLoaded', function() {
  // Load recent pages from localStorage
  const stored = localStorage.getItem('commandPaletteRecent');
  if (stored) {
    try {
      commandPaletteState.recentPages = JSON.parse(stored);
    } catch (e) {
      Logger.warn('Site', 'Failed to parse recent pages:', e);
      commandPaletteState.recentPages = [];
    }
  }

  // Keyboard shortcut: Ctrl/Cmd + J (changed from K — browser search bar conflicts on air-gapped machines)
  document.addEventListener('keydown', function(e) {
    // Ctrl/Cmd + J
    if ((e.ctrlKey || e.metaKey) && e.key === 'j') {
      e.preventDefault();
      toggleCommandPalette();
    }

    // Escape to close
    if (e.key === 'Escape' && commandPaletteState.isOpen) {
      closeCommandPalette();
    }

    // B-06: ? key opens keyboard shortcuts help (when not in input)
    if (e.key === '?' && !e.ctrlKey && !e.metaKey && !e.altKey &&
        e.target.tagName !== 'INPUT' && e.target.tagName !== 'TEXTAREA' && e.target.tagName !== 'SELECT' &&
        !e.target.isContentEditable) {
      e.preventDefault();
      toggleShortcutsHelp();
    }

    // Arrow navigation when palette is open
    if (commandPaletteState.isOpen) {
      if (e.key === 'ArrowDown') {
        e.preventDefault();
        navigateCommandPalette(1);
      } else if (e.key === 'ArrowUp') {
        e.preventDefault();
        navigateCommandPalette(-1);
      } else if (e.key === 'Enter') {
        e.preventDefault();
        selectCommandPaletteItem();
      }
    }
  });

  // Search input handler
  const searchInput = document.getElementById('commandPaletteInput');
  if (searchInput) {
    searchInput.addEventListener('input', function(e) {
      filterCommandPalette(e.target.value);
    });
  }
});

function toggleCommandPalette() {
  if (commandPaletteState.isOpen) {
    closeCommandPalette();
  } else {
    openCommandPalette();
  }
}

function openCommandPalette() {
  const palette = document.getElementById('commandPalette');
  if (!palette) return;

  commandPaletteState.isOpen = true;
  palette.style.display = 'flex';

  // Focus search input
  const searchInput = document.getElementById('commandPaletteInput');
  if (searchInput) {
    searchInput.value = '';
    searchInput.focus();
  }

  // Show recent pages initially
  filterCommandPalette('');

  // Prevent body scroll
  document.body.style.overflow = 'hidden';
}

function closeCommandPalette() {
  const palette = document.getElementById('commandPalette');
  if (!palette) return;

  commandPaletteState.isOpen = false;
  commandPaletteState.selectedIndex = -1;
  palette.style.display = 'none';

  // Restore body scroll
  document.body.style.overflow = '';
}

function filterCommandPalette(query) {
  const resultsContainer = document.getElementById('commandPaletteResults');
  if (!resultsContainer) return;

  // Get user role from page (if available)
  const userRole = getUserRole();

  // Get localized command palette pages
  const commandPalettePages = getCommandPalettePages();

  // Filter pages based on query and role
  const lowerQuery = query.toLowerCase().trim();

  if (lowerQuery === '') {
    // Show recent pages
    commandPaletteState.filteredPages = commandPaletteState.recentPages
      .map(url => commandPalettePages.find(p => p.url === url))
      .filter(p => p && canAccessPage(p, userRole))
      .slice(0, 5);
  } else {
    // Search all pages
    commandPaletteState.filteredPages = commandPalettePages
      .filter(page => {
        if (!canAccessPage(page, userRole)) return false;
        const titleMatch = page.title.toLowerCase().includes(lowerQuery);
        const subtitleMatch = page.subtitle.toLowerCase().includes(lowerQuery);
        return titleMatch || subtitleMatch;
      });
  }

  // Reset selection
  commandPaletteState.selectedIndex = commandPaletteState.filteredPages.length > 0 ? 0 : -1;

  // Render results
  renderCommandPaletteResults(lowerQuery === '');
}

function renderCommandPaletteResults(showingRecent) {
  const resultsContainer = document.getElementById('commandPaletteResults');
  if (!resultsContainer) return;

  resultsContainer.innerHTML = '';

  if (commandPaletteState.filteredPages.length === 0) {
    // Show empty state
    resultsContainer.innerHTML = `
      <div class="command-palette-empty">
        <div class="command-palette-empty-icon">🔍</div>
        <div class="command-palette-empty-text">${window.AppLocalizer.NoResultsFound}</div>
      </div>
    `;
    return;
  }

  // Show section title if showing recent
  if (showingRecent && commandPaletteState.filteredPages.length > 0) {
    const sectionTitle = document.createElement('div');
    sectionTitle.className = 'command-palette-section-title';
    sectionTitle.textContent = window.AppLocalizer.Recent;
    resultsContainer.appendChild(sectionTitle);
  }

  // Render items
  commandPaletteState.filteredPages.forEach((page, index) => {
    const item = document.createElement('a');
    item.className = 'command-palette-item';
    item.href = page.url;
    if (index === commandPaletteState.selectedIndex) {
      item.classList.add('selected');
    }

    // page.icon is a Lucide name (e.g. "home", "calendar"). Render via icon-runtime
    // if available; fall back to escaped text so legacy data never breaks the UI.
    const iconHtml = (window.Icons && window.Icons.render)
      ? window.Icons.render(page.icon, { size: 24 })
      : escapeHtml(page.icon);
    item.innerHTML = `
      <div class="command-palette-item-icon">${iconHtml}</div>
      <div class="command-palette-item-content">
        <div class="command-palette-item-title">${escapeHtml(page.title)}</div>
        <div class="command-palette-item-subtitle">${escapeHtml(page.subtitle)}</div>
      </div>
    `;

    item.addEventListener('click', function(e) {
      e.preventDefault();
      navigateToPage(page.url);
    });

    item.addEventListener('mouseenter', function() {
      commandPaletteState.selectedIndex = index;
      updateSelectedItem();
    });

    resultsContainer.appendChild(item);
  });
}

function navigateCommandPalette(direction) {
  if (commandPaletteState.filteredPages.length === 0) return;

  commandPaletteState.selectedIndex += direction;

  // Wrap around
  if (commandPaletteState.selectedIndex < 0) {
    commandPaletteState.selectedIndex = commandPaletteState.filteredPages.length - 1;
  } else if (commandPaletteState.selectedIndex >= commandPaletteState.filteredPages.length) {
    commandPaletteState.selectedIndex = 0;
  }

  updateSelectedItem();
}

function updateSelectedItem() {
  const items = document.querySelectorAll('.command-palette-item');
  // B-001-EXT: Respect reduced motion preference for scroll behavior
  const reducedMotion = window.ReducedMotion && window.ReducedMotion.isEnabled();
  const scrollBehavior = reducedMotion ? 'auto' : 'smooth';

  items.forEach((item, index) => {
    if (index === commandPaletteState.selectedIndex) {
      item.classList.add('selected');
      item.scrollIntoView({ block: 'nearest', behavior: scrollBehavior });
    } else {
      item.classList.remove('selected');
    }
  });
}

function selectCommandPaletteItem() {
  if (commandPaletteState.selectedIndex < 0 ||
      commandPaletteState.selectedIndex >= commandPaletteState.filteredPages.length) {
    return;
  }

  const selectedPage = commandPaletteState.filteredPages[commandPaletteState.selectedIndex];
  navigateToPage(selectedPage.url);
}

function navigateToPage(url) {
  // Add to recent pages
  addToRecentPages(url);

  // Close palette
  closeCommandPalette();

  // Navigate
  window.location.href = url;
}

function addToRecentPages(url) {
  // Remove if already exists
  commandPaletteState.recentPages = commandPaletteState.recentPages.filter(u => u !== url);

  // Add to front
  commandPaletteState.recentPages.unshift(url);

  // Keep only last 10
  commandPaletteState.recentPages = commandPaletteState.recentPages.slice(0, 10);

  // Save to localStorage
  try {
    localStorage.setItem('commandPaletteRecent', JSON.stringify(commandPaletteState.recentPages));
  } catch (e) {
    Logger.warn('Site', 'Failed to save recent pages:', e);
  }
}

function canAccessPage(page, userRole) {
  if (!page.roles || page.roles.includes('all')) return true;
  if (!userRole) return true; // Show all if role is unknown
  return page.roles.includes(userRole);
}

function getUserRole() {
  // Read role from body data attribute (set by _Layout.cshtml)
  var body = document.body;
  var role = body.getAttribute('data-role');
  if (role) return role;

  // Fallback: infer from sidebar links
  var sidebar = document.querySelector('.app-sidebar-nav');
  if (!sidebar) return null;

  if (sidebar.querySelector('a[href*="/Admin/Companies"]')) return 'Owner';
  if (sidebar.querySelector('a[href*="/Admin/Users"]')) return 'Manager';
  if (sidebar.querySelector('a[href*="/My/Profile"]')) return 'Employee';

  return null;
}

// Make function globally accessible
window.closeCommandPalette = closeCommandPalette;

// ============= USER MENU NAVIGATION =============

// Navigate to profile when clicking user menu
document.addEventListener('DOMContentLoaded', function() {
  const userMenu = document.querySelector('.user-menu');
  if (userMenu) {
    userMenu.style.cursor = 'pointer';
    userMenu.addEventListener('click', function(e) {
      e.preventDefault();
      window.location.href = '/My/Profile';
    });
  }
});

// ============= B-06: KEYBOARD SHORTCUTS HELP DIALOG =============
function toggleShortcutsHelp() {
  let dialog = document.getElementById('shortcutsHelpDialog');
  if (dialog) {
    dialog.remove();
    return;
  }
  const shortcuts = [
    { keys: 'Ctrl+J', desc: window.AppLocalizer?.CommandPalette || 'Command Palette' },
    { keys: '?', desc: window.AppLocalizer?.KeyboardShortcuts || 'Keyboard Shortcuts' },
    { keys: 'Esc', desc: window.AppLocalizer?.CloseDialog || 'Close Dialog' },
    { keys: '\u2190 / h', desc: window.AppLocalizer?.PreviousMonth || 'Previous Month (Calendar)' },
    { keys: '\u2192 / l', desc: window.AppLocalizer?.NextMonth || 'Next Month (Calendar)' },
    { keys: 't / Home', desc: window.AppLocalizer?.TodayCalendar || 'Today (Calendar)' },
  ];
  dialog = document.createElement('div');
  dialog.id = 'shortcutsHelpDialog';
  dialog.style.cssText = 'position:fixed;inset:0;z-index:9999;display:flex;align-items:center;justify-content:center;background:rgba(0,0,0,0.5);';
  dialog.innerHTML = `
    <div style="background:var(--surface,#fff);border-radius:0.75rem;padding:1.5rem;max-width:400px;width:90%;box-shadow:0 8px 32px rgba(0,0,0,0.2);">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:1rem;">
        <h3 style="margin:0;font-size:1.125rem;">${window.AppLocalizer?.KeyboardShortcuts || 'Keyboard Shortcuts'}</h3>
        <button onclick="document.getElementById('shortcutsHelpDialog').remove()" style="background:none;border:none;font-size:1.25rem;cursor:pointer;color:var(--text-muted,#666);">&times;</button>
      </div>
      <table style="width:100%;border-collapse:collapse;">
        ${shortcuts.map(s => `<tr style="border-bottom:1px solid var(--border,#eee);">
          <td style="padding:0.5rem 0;"><kbd style="background:var(--surface-soft,#f4f4f4);padding:0.15rem 0.5rem;border-radius:0.25rem;font-size:0.85rem;border:1px solid var(--border,#ddd);">${s.keys}</kbd></td>
          <td style="padding:0.5rem 0;padding-left:1rem;color:var(--text-muted,#666);font-size:0.875rem;">${s.desc}</td>
        </tr>`).join('')}
      </table>
    </div>`;
  dialog.addEventListener('click', function(e) { if (e.target === dialog) dialog.remove(); });
  document.body.appendChild(dialog);
}

// ============= LOCALIZATION BRIDGE =============
// This file cannot use Razor's @Localizer since it's a standalone .js file.
// All user-facing strings reference window.AppLocalizer.KeyName with English fallbacks.
// The window.AppLocalizer object is populated server-side in _LocalizationScript.cshtml
// (rendered in _Layout.cshtml), which uses @Localizer to emit localized values as JSON.
// To add a new localized string: 1) Add the key to _LocalizationScript.cshtml,
// 2) Add the resource to SharedResources.resx, 3) Reference as window.AppLocalizer?.KeyName || 'fallback'.
