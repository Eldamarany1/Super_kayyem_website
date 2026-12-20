/**
 * rich-text-editor.js — Custom WYSIWYG Editor Script
 * Super Kayyem Admin Articles
 */

export function execRteCommand(editorId, command, value = null) {
    const editor = document.getElementById(editorId);
    if (!editor) return;
    editor.focus();
    if (command === 'formatBlock' && value && !value.startsWith('<')) {
        value = '<' + value + '>';
    }
    document.execCommand(command, false, value);
    syncRteField(editorId);
}

// Expose globally for legacy inline onclick handlers
window.execRteCommand = execRteCommand;

export function syncRteField(editorId) {
    const editor = document.getElementById(editorId);
    if (!editor) return;
    const targetId = editor.getAttribute('data-target');
    const hiddenInput = document.getElementById(targetId);
    if (!hiddenInput) return;

    const rawHtml = editor.innerHTML.trim();
    const text = editor.textContent.trim();
    if (!text && (!rawHtml || rawHtml === '<p><br></p>' || rawHtml === '<br>' || rawHtml === '<div><br></div>')) {
        hiddenInput.value = '';
    } else {
        hiddenInput.value = rawHtml;
    }
}

window.syncRteField = syncRteField;

document.addEventListener('DOMContentLoaded', () => {
    // Prevent selection loss when clicking toolbar buttons
    document.querySelectorAll('.sk-rte-btn').forEach(btn => {
        btn.addEventListener('mousedown', (e) => {
            e.preventDefault();
        });
    });

    // Initialize editor content from hidden inputs
    document.querySelectorAll('.sk-rte-editor').forEach(editor => {
        const targetId = editor.getAttribute('data-target');
        const hiddenInput = document.getElementById(targetId);
        if (hiddenInput && hiddenInput.value) {
            editor.innerHTML = hiddenInput.value;
        }
        editor.addEventListener('input', () => syncRteField(editor.id));
        editor.addEventListener('blur', () => syncRteField(editor.id));
    });

    const form = document.getElementById('articleForm');
    if (form) {
        form.addEventListener('submit', (e) => {
            document.querySelectorAll('.sk-rte-editor').forEach(editor => {
                syncRteField(editor.id);
            });

            // Client-side guard for required rich text editors
            const intro = document.getElementById('IntroInput')?.value.trim();
            const body = document.getElementById('BodyInput')?.value.trim();
            const concl = document.getElementById('ConclusionInput')?.value.trim();

            if (!intro || !body || !concl) {
                e.preventDefault();
                let missing = [];
                if (!intro) missing.push('مقدمة المقال');
                if (!body) missing.push('موضوع المقال');
                if (!concl) missing.push('خاتمة المقال');

                alert('⚠️ يرجى كتابة محتوى الأقسام التالية قبل الحفظ:\n• ' + missing.join('\n• '));

                if (!intro) document.getElementById('rteIntro')?.focus();
                else if (!body) document.getElementById('rteBody')?.focus();
                else if (!concl) document.getElementById('rteConclusion')?.focus();
            }
        });
    }
});

