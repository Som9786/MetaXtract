import Markdown from 'react-markdown';
import remarkGfm from 'remark-gfm';

// Rendered Markdown for the file preview. Raw HTML in the document is not rendered (no rehype-raw), and
// react-markdown drops unsafe link targets such as javascript: URLs. Images are not loaded: the documents are
// local files, and a remote image would be fetched from wherever it points.
export default function MarkdownView({ text }: { text: string }) {
  return (
    <div className="markdown-preview">
      <Markdown
        remarkPlugins={[remarkGfm]}
        skipHtml
        disallowedElements={['img']}
        unwrapDisallowed
        components={{ a: ({ node: _node, ...props }) => <a {...props} target="_blank" rel="noopener noreferrer" /> }}
      >
        {text}
      </Markdown>
    </div>
  );
}
