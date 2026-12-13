'use strict';
/**
 * The shared fake page (page_dom.js) has a classList.toggle with no `force` argument that also loses its `this` (a bug of that helper,
 * harmless to every test that never reaches a toggle). The Free Text editor toggles its full-screen class with `force`, so a test that
 * opens the real editor gives the elements of ITS page a real classList. Per instance on purpose: the helper's prototype is shared by
 * every test file of the process (`node --test tests/js/` loads them all into one).
 */
function withRealClassList(doc) {
    const create = doc.createElement.bind(doc);
    doc.createElement = (tag) => {
        const element = create(tag);
        Object.defineProperty(element, 'classList', {
            get() {
                const list = () => element.className.split(/\s+/).filter(Boolean);
                const api = {
                    contains: (c) => list().includes(c),
                    add: (c) => { if (!list().includes(c)) element.className = list().concat(c).join(' '); },
                    remove: (c) => { element.className = list().filter((x) => x !== c).join(' '); },
                    toggle: (c, force) => {
                        const on = force === undefined ? !list().includes(c) : !!force;
                        if (on) api.add(c); else api.remove(c);
                        return on;
                    }
                };
                return api;
            }
        });
        return element;
    };
}

module.exports = { withRealClassList };
