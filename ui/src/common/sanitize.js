import DOMPurify from 'dompurify';

// Owner-written block messages may use simple formatting and links, nothing that can run script or restyle the page
const config = {
    ALLOWED_TAGS: ['a', 'b', 'strong', 'i', 'em', 'u', 'br', 'p', 'ul', 'ol', 'li', 'code'],
    ALLOWED_ATTR: ['href', 'title'],
    ALLOWED_URI_REGEXP: /^(?:https?:|mailto:|\/(?!\/))/i
};

DOMPurify.addHook('afterSanitizeAttributes', node => {
    if (node.tagName === 'A') {
        node.setAttribute('rel', 'noopener noreferrer');
    }
});

/** Returns owner-supplied message HTML with everything but basic formatting and http(s)/mailto links removed. */
export const sanitizeMessage = html => DOMPurify.sanitize(html || '', config);
